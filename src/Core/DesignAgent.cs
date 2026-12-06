using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Text;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class LightTrial
    {
        [DataMember(Name = "ohms")] public double Ohms { get; set; }
        [DataMember(Name = "darkAmps")] public double DarkAmps { get; set; }
        [DataMember(Name = "brightAmps")] public double BrightAmps { get; set; }
        [DataMember(Name = "passed")] public bool Passed { get; set; }
    }

    [DataContract]
    public sealed class DesignReport
    {
        [DataMember(Name = "passed")] public bool Passed { get; set; }
        [DataMember(Name = "planner")] public string Planner { get; set; }
        [DataMember(Name = "trials")] public List<LightTrial> Trials { get; set; }
        [IgnoreDataMember] public Project Project { get; set; }
    }

    public sealed class ModelPlanner
    {
        private readonly Uri endpoint;
        private readonly string model;
        private readonly string token;
        private readonly int maxTokens;

        public ModelPlanner(string endpoint, string model, string token, int maxTokens)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out this.endpoint) ||
                (this.endpoint.Scheme != "https" && !(this.endpoint.Scheme == "http" && this.endpoint.IsLoopback)) ||
                !string.IsNullOrEmpty(this.endpoint.UserInfo) || string.IsNullOrWhiteSpace(model) ||
                model.Length > 120 || maxTokens < 64 || maxTokens > 512)
                throw new ArgumentException("请输入 HTTPS 模型端点（本机允许 HTTP）、模型 ID 和 64–512 的单次输出 token 上限。");
            this.model = model;
            this.token = token;
            this.maxTokens = maxTokens;
        }

        public double Suggest(LightTrial trial)
        {
            var prompt = "A real ngspice night-light test measured: " + Json.ToString(trial) +
                ". Choose a different ballast resistance in [47,680] ohms. Dark target is 0.008–0.015 A; bright ceiling is 0.0001 A." +
                " Respond only with one JSON object: {\"ohms\":220}.";
            var suggestion = Json.FromString<Suggestion>(Complete(null, prompt));
            if (suggestion == null || !Circuit.Finite(suggestion.Ohms)) throw new InvalidDataException("模型回应的阻值无效。");
            return suggestion.Ohms;
        }

        public string Complete(string system, string prompt)
        {
            var messages = new List<Message>();
            if (!string.IsNullOrEmpty(system)) messages.Add(new Message { Role = "system", Content = system });
            messages.Add(new Message { Role = "user", Content = prompt });
            var payload = Encoding.UTF8.GetBytes(Json.ToString(new Request { Model = model, MaxTokens = maxTokens,
                Messages = messages.ToArray() }));
            var request = (HttpWebRequest)WebRequest.Create(endpoint);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.AllowAutoRedirect = false;
            if (endpoint.IsLoopback) request.Proxy = null;
            request.Timeout = request.ReadWriteTimeout = 12000;
            request.ContentLength = payload.Length;
            if (!string.IsNullOrWhiteSpace(token)) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            using (var stream = request.GetRequestStream()) stream.Write(payload, 0, payload.Length);
            using (var response = request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                var buffer = new char[65537];
                var chars = reader.ReadBlock(buffer, 0, buffer.Length);
                if (chars > 65536) throw new InvalidDataException("模型响应超过大小上限。");
                var reply = Json.FromString<Response>(new string(buffer, 0, chars));
                var choice = reply == null || reply.Choices == null ? null : reply.Choices.FirstOrDefault();
                if (choice == null || choice.Message == null || string.IsNullOrWhiteSpace(choice.Message.Content))
                    throw new InvalidDataException("模型没有返回可读取的内容。");
                return choice.Message.Content.Trim();
            }
        }

        [DataContract] private sealed class Request
        {
            [DataMember(Name = "model")] public string Model;
            [DataMember(Name = "max_tokens")] public int MaxTokens;
            [DataMember(Name = "messages")] public Message[] Messages;
        }
        [DataContract] private sealed class Message
        {
            [DataMember(Name = "role")] public string Role;
            [DataMember(Name = "content")] public string Content;
        }
        [DataContract] private sealed class Response
        {
            [DataMember(Name = "choices")] public Choice[] Choices { get; set; }
        }
        [DataContract] private sealed class Choice
        {
            [DataMember(Name = "message")] public Message Message { get; set; }
        }
        [DataContract] private sealed class Suggestion
        {
            [DataMember(Name = "ohms", IsRequired = true)] public double Ohms { get; set; }
        }
    }

    public static class DesignAgent
    {
        public static DesignReport Light(ISolver solver, int maxEdits, Func<LightTrial, double> planner = null)
        {
            if (maxEdits < 0 || maxEdits > 6) throw new ArgumentOutOfRangeException("maxEdits", "候选修改次数须为 0–6。");
            var start = Project.Create(Samples.Lamp);
            start.Environment.Lux = 5;
            var session = new EngineeringSession(start, solver);
            Add(session, Circuit.Voltage, "V1", "vin", "0", 5);
            Add(session, Circuit.Resistor, "R1", "vin", "led", 47);
            Add(session, Circuit.Led, "D1", "led", "return", 1e-20);
            Add(session, Circuit.PhotoSwitch, "R2", "return", "0", 100);
            session.Validate();

            var report = new DesignReport { Trials = new List<LightTrial>(), Planner = planner == null ? "离线反馈算法" : "用户模型接口" };
            var ohms = 47.0;
            for (var i = 0; i <= maxEdits; i++)
            {
                var dark = session.Simulate("op", new Conditions { Lux = 5, TempC = 27 });
                var bright = session.Simulate("op", new Conditions { Lux = 10000, TempC = 27 });
                var a = Current(dark, ohms);
                var b = Current(bright, ohms);
                var trial = new LightTrial { Ohms = ohms, DarkAmps = a, BrightAmps = b,
                    Passed = a >= 0.008 && a <= 0.015 && Math.Abs(b) <= 0.0001 };
                report.Trials.Add(trial);
                if (trial.Passed)
                {
                    report.Passed = true;
                    report.Project = session.Read();
                    return report;
                }
                if (i == maxEdits) break;
                var proposal = planner != null ? planner(trial) : Math.Max(47, Math.Min(680, Math.Round(ohms * a / 0.012 / 10) * 10));
                if (!Circuit.Finite(proposal) || proposal < 47 || proposal > 680 ||
                    report.Trials.Any(previous => Math.Abs(previous.Ohms - proposal) < 1e-6))
                    throw new InvalidOperationException("Agent 提议的阻值已使用或超出 47–680 Ω。");
                session.Apply(new EngineeringEdit { Revision = session.Revision, Operation = "set_parameter", Target = "R1", Value = proposal });
                ohms = proposal;
            }
            return report;
        }

        private static void Add(EngineeringSession session, string kind, string reference, string positive, string negative, double value)
        {
            session.Apply(new EngineeringEdit { Revision = session.Revision, Operation = "add_part", Kind = kind,
                Target = reference, Positive = positive, Negative = negative, Value = value });
        }

        private static double Current(Simulation simulation, double ohms)
        {
            return (Measurements.Read(simulation, "v(vin)", null, "V") -
                    Measurements.Read(simulation, "v(led)", null, "V")) / ohms;
        }
    }
}
