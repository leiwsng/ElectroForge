using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Text;
using System.Web.Script.Serialization;

namespace ElectroForge.Core
{
    /// <summary>
    /// Unified AI model provider interface supporting OpenAI-compatible, Gemini native,
    /// and Claude native APIs with native tool calling. Credentials are kept in memory only.
    /// </summary>
    public interface IModelProvider
    {
        string ProviderName { get; }
        string ModelId { get; }
        ModelTurnResult CompleteWithTools(string systemPrompt, IList<ModelMessage> messages, IList<ModelToolDef> tools);
    }

    public sealed class ModelMessage
    {
        public string Role { get; set; }        // "user", "assistant", "tool"
        public string Content { get; set; }
        public string ImagePngBase64 { get; set; }
        public string ToolCallId { get; set; }
        public string ToolName { get; set; }
        public List<ModelToolCall> ToolCalls { get; set; }
    }

    public sealed class ModelToolDef
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public Dictionary<string, object> ParametersSchema { get; set; }
    }

    public sealed class ModelToolCall
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public Dictionary<string, object> Arguments { get; set; }
    }

    public sealed class ModelTurnResult
    {
        public List<ModelToolCall> ToolCalls { get; set; }
        public string Text { get; set; }

        public ModelTurnResult()
        {
            ToolCalls = new List<ModelToolCall>();
        }
    }

    public static class ModelProviderFactory
    {
        public const string OpenAi = "openai";
        public const string Gemini = "gemini";
        public const string Claude = "claude";

        public static IModelProvider Create(string provider, string endpoint, string model, string apiKey, int maxTokens)
        {
            var kind = (provider ?? OpenAi).Trim().ToLowerInvariant();
            if (kind == Gemini) return new GeminiProvider(endpoint, model, apiKey, maxTokens);
            if (kind == Claude) return new ClaudeProvider(endpoint, model, apiKey, maxTokens);
            if (kind == OpenAi) return new OpenAiCompatibleProvider(endpoint, model, apiKey, maxTokens);
            throw new ArgumentException("不支持的模型协议：" + provider + "（支持 openai、gemini、claude）。");
        }

        internal static Uri ValidateEndpoint(string endpoint, string defaultEndpoint)
        {
            var raw = string.IsNullOrWhiteSpace(endpoint) ? defaultEndpoint : endpoint.Trim();
            Uri uri;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out uri) ||
                (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) ||
                !string.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException("模型端点须为 HTTPS URL（本机回环允许 HTTP），且不能包含内嵌凭据。");
            return uri;
        }

        internal static void ValidateModelAndBudget(string model, int maxTokens)
        {
            if (string.IsNullOrWhiteSpace(model) || model.Length > 120)
                throw new ArgumentException("模型 ID 无效。");
            if (maxTokens < 64 || maxTokens > 4096)
                throw new ArgumentException("单次输出 token 上限须在 64–4096 之间。");
        }

        internal static Dictionary<string, object> PostJson(Uri uri, Dictionary<string, string> headers, object body)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 };
            var payload = Encoding.UTF8.GetBytes(serializer.Serialize(body));
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.AllowAutoRedirect = false;
            if (uri.IsLoopback) request.Proxy = null;
            request.Timeout = request.ReadWriteTimeout = 30000;
            request.ContentLength = payload.Length;
            if (headers != null)
            {
                foreach (var kv in headers)
                    request.Headers[kv.Key] = kv.Value;
            }
            try
            {
                using (var stream = request.GetRequestStream()) stream.Write(payload, 0, payload.Length);
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    var buffer = new char[262145];
                    var chars = reader.ReadBlock(buffer, 0, buffer.Length);
                    if (chars > 262144) throw new InvalidDataException("模型响应超过 256 KiB 大小上限。");
                    var text = new string(buffer, 0, chars);
                    var parsed = serializer.DeserializeObject(text) as Dictionary<string, object>;
                    if (parsed == null) throw new InvalidDataException("模型未返回有效的 JSON 对象。");
                    return parsed;
                }
            }
            catch (WebException wex)
            {
                var detail = wex.Message;
                if (wex.Response != null)
                {
                    try
                    {
                        using (var resp = wex.Response)
                        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        {
                            var errBody = sr.ReadToEnd();
                            if (!string.IsNullOrWhiteSpace(errBody))
                            {
                                errBody = errBody.Trim();
                                if (errBody.Length > 400) errBody = errBody.Substring(0, 400) + "...";
                                detail += " | 服务端响应: " + errBody;
                            }
                        }
                    }
                    catch { }
                }
                throw new InvalidDataException("模型 HTTP 请求失败：" + detail, wex);
            }
        }

        internal static Dictionary<string, object> ParseJsonObject(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new Dictionary<string, object>();
            var trimmed = text.Trim();
            // Strip optional <think>...</think> reasoning blocks emitted by real reasoning models.
            var thinkEnd = trimmed.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (thinkEnd >= 0) trimmed = trimmed.Substring(thinkEnd + 8).Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var nl = trimmed.IndexOf('\n');
                var close = trimmed.LastIndexOf("```", StringComparison.Ordinal);
                if (nl >= 0 && close > nl) trimmed = trimmed.Substring(nl + 1, close - nl - 1).Trim();
            }
            var firstBrace = trimmed.IndexOf('{');
            var lastBrace = trimmed.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
                trimmed = trimmed.Substring(firstBrace, lastBrace - firstBrace + 1);
            var serializer = new JavaScriptSerializer();
            try
            {
                return serializer.DeserializeObject(trimmed) as Dictionary<string, object> ?? new Dictionary<string, object>();
            }
            catch
            {
                return new Dictionary<string, object>();
            }
        }
    }

    /// <summary>OpenAI-compatible chat/completions provider with native tools + JSON fallback.</summary>
    public sealed class OpenAiCompatibleProvider : IModelProvider
    {
        private readonly Uri endpoint;
        private readonly string model;
        private readonly string apiKey;
        private readonly int maxTokens;

        public string ProviderName { get { return ModelProviderFactory.OpenAi; } }
        public string ModelId { get { return model; } }

        public OpenAiCompatibleProvider(string endpoint, string model, string apiKey, int maxTokens)
        {
            this.endpoint = ModelProviderFactory.ValidateEndpoint(endpoint, "https://api.openai.com/v1/chat/completions");
            ModelProviderFactory.ValidateModelAndBudget(model, maxTokens);
            this.model = model;
            this.apiKey = apiKey;
            this.maxTokens = maxTokens;
        }

        public ModelTurnResult CompleteWithTools(string systemPrompt, IList<ModelMessage> messages, IList<ModelToolDef> tools)
        {
            var serializer = new JavaScriptSerializer();
            var wireMsgs = new List<object>();
            if (!string.IsNullOrEmpty(systemPrompt))
                wireMsgs.Add(new Dictionary<string, object> { { "role", "system" }, { "content", systemPrompt } });
            foreach (var m in messages)
            {
                if (m.Role == "tool")
                {
                    wireMsgs.Add(new Dictionary<string, object>
                    {
                        { "role", "tool" },
                        { "tool_call_id", m.ToolCallId ?? "call_0" },
                        { "content", m.Content ?? "" }
                    });
                }
                else if (m.Role == "assistant" && m.ToolCalls != null && m.ToolCalls.Count > 0)
                {
                    var calls = m.ToolCalls.Select(tc => (object)new Dictionary<string, object>
                    {
                        { "id", tc.Id },
                        { "type", "function" },
                        { "function", new Dictionary<string, object> { { "name", tc.Name }, { "arguments", serializer.Serialize(tc.Arguments ?? new Dictionary<string, object>()) } } }
                    }).ToArray();
                    wireMsgs.Add(new Dictionary<string, object>
                    {
                        { "role", "assistant" },
                        { "content", m.Content ?? "" },
                        { "tool_calls", calls }
                    });
                }
                else if (!string.IsNullOrEmpty(m.ImagePngBase64))
                {
                    wireMsgs.Add(new Dictionary<string, object>
                    {
                        { "role", m.Role },
                        { "content", new object[]
                            {
                                new Dictionary<string, object> { { "type", "text" }, { "text", m.Content ?? "" } },
                                new Dictionary<string, object>
                                {
                                    { "type", "image_url" },
                                    { "image_url", new Dictionary<string, object> { { "url", "data:image/png;base64," + m.ImagePngBase64 } } }
                                }
                            }
                        }
                    });
                }
                else
                {
                    wireMsgs.Add(new Dictionary<string, object> { { "role", m.Role }, { "content", m.Content ?? "" } });
                }
            }

            var req = new Dictionary<string, object>
            {
                { "model", model },
                { "max_tokens", maxTokens },
                { "messages", wireMsgs }
            };
            if (tools != null && tools.Count > 0)
            {
                req["tools"] = tools.Select(t => (object)new Dictionary<string, object>
                {
                    { "type", "function" },
                    { "function", new Dictionary<string, object>
                        {
                            { "name", t.Name },
                            { "description", t.Description },
                            { "parameters", t.ParametersSchema }
                        }
                    }
                }).ToArray();
            }

            var headers = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(apiKey)) headers["Authorization"] = "Bearer " + apiKey;
            var resp = ModelProviderFactory.PostJson(endpoint, headers, req);

            var result = new ModelTurnResult();
            var choices = resp.ContainsKey("choices") ? resp["choices"] as object[] : null;
            var first = choices != null && choices.Length > 0 ? choices[0] as Dictionary<string, object> : null;
            var msg = first != null && first.ContainsKey("message") ? first["message"] as Dictionary<string, object> : null;
            if (msg == null) throw new InvalidDataException("OpenAI 响应缺少 choices[0].message。");

            if (msg.ContainsKey("content") && msg["content"] is string)
                result.Text = ((string)msg["content"]).Trim();

            var rawCalls = msg.ContainsKey("tool_calls") ? msg["tool_calls"] as object[] : null;
            if (rawCalls != null)
            {
                var idx = 0;
                foreach (var item in rawCalls)
                {
                    var d = item as Dictionary<string, object>;
                    var fn = d != null && d.ContainsKey("function") ? d["function"] as Dictionary<string, object> : null;
                    if (fn == null || !fn.ContainsKey("name")) continue;
                    var argsRaw = fn.ContainsKey("arguments") ? fn["arguments"] : null;
                    var args = argsRaw is string ? ModelProviderFactory.ParseJsonObject((string)argsRaw)
                        : (argsRaw as Dictionary<string, object> ?? new Dictionary<string, object>());
                    result.ToolCalls.Add(new ModelToolCall
                    {
                        Id = d.ContainsKey("id") && d["id"] is string ? (string)d["id"] : "call_" + (idx++),
                        Name = (string)fn["name"],
                        Arguments = args
                    });
                }
            }
            return result;
        }
    }

    /// <summary>Google Gemini native generateContent provider with functionDeclarations.</summary>
    public sealed class GeminiProvider : IModelProvider
    {
        private readonly Uri endpoint;
        private readonly string model;
        private readonly string apiKey;
        private readonly int maxTokens;

        public string ProviderName { get { return ModelProviderFactory.Gemini; } }
        public string ModelId { get { return model; } }

        public GeminiProvider(string endpoint, string model, string apiKey, int maxTokens)
        {
            ModelProviderFactory.ValidateModelAndBudget(model, maxTokens);
            var defaultUrl = "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent";
            this.endpoint = ModelProviderFactory.ValidateEndpoint(endpoint, defaultUrl);
            this.model = model;
            this.apiKey = apiKey;
            this.maxTokens = maxTokens;
        }

        private static void AddGeminiUserParts(List<object> contents, params object[] newParts)
        {
            if (contents.Count > 0)
            {
                var last = contents[contents.Count - 1] as Dictionary<string, object>;
                if (last != null && Equals(last["role"], "user") && last.ContainsKey("parts") && last["parts"] is object[])
                {
                    var prev = (object[])last["parts"];
                    last["parts"] = prev.Concat(newParts).ToArray();
                    return;
                }
            }
            contents.Add(new Dictionary<string, object> { { "role", "user" }, { "parts", newParts } });
        }

        public ModelTurnResult CompleteWithTools(string systemPrompt, IList<ModelMessage> messages, IList<ModelToolDef> tools)
        {
            var contents = new List<object>();
            foreach (var m in messages)
            {
                if (m.Role == "tool")
                {
                    AddGeminiUserParts(contents, new Dictionary<string, object>
                    {
                        { "functionResponse", new Dictionary<string, object>
                            {
                                { "name", m.ToolName ?? "tool" },
                                { "response", new Dictionary<string, object> { { "result", m.Content ?? "" } } }
                            }
                        }
                    });
                }
                else if (m.Role == "assistant" && m.ToolCalls != null && m.ToolCalls.Count > 0)
                {
                    var parts = new List<object>();
                    foreach (var tc in m.ToolCalls)
                    {
                        parts.Add(new Dictionary<string, object>
                        {
                            { "functionCall", new Dictionary<string, object>
                                {
                                    { "name", tc.Name },
                                    { "args", tc.Arguments ?? new Dictionary<string, object>() }
                                }
                            }
                        });
                    }
                    contents.Add(new Dictionary<string, object> { { "role", "model" }, { "parts", parts.ToArray() } });
                }
                else
                {
                    var parts = new List<object> { new Dictionary<string, object> { { "text", m.Content ?? "" } } };
                    if (!string.IsNullOrEmpty(m.ImagePngBase64))
                    {
                        parts.Add(new Dictionary<string, object>
                        {
                            { "inlineData", new Dictionary<string, object> { { "mimeType", "image/png" }, { "data", m.ImagePngBase64 } } }
                        });
                    }
                    if (m.Role == "assistant")
                        contents.Add(new Dictionary<string, object> { { "role", "model" }, { "parts", parts.ToArray() } });
                    else
                        AddGeminiUserParts(contents, parts.ToArray());
                }
            }

            var req = new Dictionary<string, object>
            {
                { "contents", contents.ToArray() },
                { "generationConfig", new Dictionary<string, object> { { "maxOutputTokens", maxTokens } } }
            };
            if (!string.IsNullOrEmpty(systemPrompt))
            {
                req["systemInstruction"] = new Dictionary<string, object>
                {
                    { "parts", new object[] { new Dictionary<string, object> { { "text", systemPrompt } } } }
                };
            }
            if (tools != null && tools.Count > 0)
            {
                req["tools"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        { "functionDeclarations", tools.Select(t => (object)new Dictionary<string, object>
                            {
                                { "name", t.Name },
                                { "description", t.Description },
                                { "parameters", t.ParametersSchema }
                            }).ToArray()
                        }
                    }
                };
            }

            var headers = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(apiKey)) headers["x-goog-api-key"] = apiKey;
            var resp = ModelProviderFactory.PostJson(endpoint, headers, req);

            var result = new ModelTurnResult();
            var candidates = resp.ContainsKey("candidates") ? resp["candidates"] as object[] : null;
            var first = candidates != null && candidates.Length > 0 ? candidates[0] as Dictionary<string, object> : null;
            var content = first != null && first.ContainsKey("content") ? first["content"] as Dictionary<string, object> : null;
            var respParts = content != null && content.ContainsKey("parts") ? content["parts"] as object[] : null;
            if (respParts == null) throw new InvalidDataException("Gemini 响应缺少 candidates[0].content.parts。");

            var textBuf = new StringBuilder();
            var idx = 0;
            foreach (var p in respParts)
            {
                var part = p as Dictionary<string, object>;
                if (part == null) continue;
                if (part.ContainsKey("text") && part["text"] is string)
                    textBuf.Append((string)part["text"]);
                if (part.ContainsKey("functionCall") && part["functionCall"] is Dictionary<string, object>)
                {
                    var fc = (Dictionary<string, object>)part["functionCall"];
                    result.ToolCalls.Add(new ModelToolCall
                    {
                        Id = "gemini_call_" + (idx++),
                        Name = fc.ContainsKey("name") ? Convert.ToString(fc["name"]) : "",
                        Arguments = fc.ContainsKey("args") && fc["args"] is Dictionary<string, object>
                            ? (Dictionary<string, object>)fc["args"]
                            : new Dictionary<string, object>()
                    });
                }
            }
            result.Text = textBuf.ToString().Trim();
            return result;
        }
    }

    /// <summary>Anthropic Claude native Messages API provider with tool_use.</summary>
    public sealed class ClaudeProvider : IModelProvider
    {
        private readonly Uri endpoint;
        private readonly string model;
        private readonly string apiKey;
        private readonly int maxTokens;

        public string ProviderName { get { return ModelProviderFactory.Claude; } }
        public string ModelId { get { return model; } }

        public ClaudeProvider(string endpoint, string model, string apiKey, int maxTokens)
        {
            this.endpoint = ModelProviderFactory.ValidateEndpoint(endpoint, "https://api.anthropic.com/v1/messages");
            ModelProviderFactory.ValidateModelAndBudget(model, maxTokens);
            this.model = model;
            this.apiKey = apiKey;
            this.maxTokens = maxTokens;
        }

        private static void AddClaudeUserBlocks(List<object> wireMsgs, params object[] newBlocks)
        {
            if (wireMsgs.Count > 0)
            {
                var last = wireMsgs[wireMsgs.Count - 1] as Dictionary<string, object>;
                if (last != null && Equals(last["role"], "user") && last.ContainsKey("content") && last["content"] is object[])
                {
                    var prev = (object[])last["content"];
                    last["content"] = prev.Concat(newBlocks).ToArray();
                    return;
                }
            }
            wireMsgs.Add(new Dictionary<string, object> { { "role", "user" }, { "content", newBlocks } });
        }

        public ModelTurnResult CompleteWithTools(string systemPrompt, IList<ModelMessage> messages, IList<ModelToolDef> tools)
        {
            var wireMsgs = new List<object>();
            foreach (var m in messages)
            {
                if (m.Role == "tool")
                {
                    AddClaudeUserBlocks(wireMsgs, new Dictionary<string, object>
                    {
                        { "type", "tool_result" },
                        { "tool_use_id", m.ToolCallId ?? "toolu_0" },
                        { "content", m.Content ?? "" }
                    });
                }
                else if (m.Role == "assistant" && m.ToolCalls != null && m.ToolCalls.Count > 0)
                {
                    var blocks = new List<object>();
                    foreach (var tc in m.ToolCalls)
                    {
                        blocks.Add(new Dictionary<string, object>
                        {
                            { "type", "tool_use" },
                            { "id", tc.Id },
                            { "name", tc.Name },
                            { "input", tc.Arguments ?? new Dictionary<string, object>() }
                        });
                    }
                    wireMsgs.Add(new Dictionary<string, object> { { "role", "assistant" }, { "content", blocks.ToArray() } });
                }
                else if (!string.IsNullOrEmpty(m.ImagePngBase64))
                {
                    var blocks = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            { "type", "image" },
                            { "source", new Dictionary<string, object>
                                {
                                    { "type", "base64" },
                                    { "media_type", "image/png" },
                                    { "data", m.ImagePngBase64 }
                                }
                            }
                        },
                        new Dictionary<string, object> { { "type", "text" }, { "text", m.Content ?? "" } }
                    };
                    if (m.Role == "assistant")
                        wireMsgs.Add(new Dictionary<string, object> { { "role", "assistant" }, { "content", blocks } });
                    else
                        AddClaudeUserBlocks(wireMsgs, blocks);
                }
                else
                {
                    if (m.Role == "assistant")
                        wireMsgs.Add(new Dictionary<string, object> { { "role", "assistant" }, { "content", m.Content ?? "" } });
                    else
                        AddClaudeUserBlocks(wireMsgs, new Dictionary<string, object> { { "type", "text" }, { "text", m.Content ?? "" } });
                }
            }

            var req = new Dictionary<string, object>
            {
                { "model", model },
                { "max_tokens", maxTokens },
                { "messages", wireMsgs.ToArray() }
            };
            if (!string.IsNullOrEmpty(systemPrompt)) req["system"] = systemPrompt;
            if (tools != null && tools.Count > 0)
            {
                req["tools"] = tools.Select(t => (object)new Dictionary<string, object>
                {
                    { "name", t.Name },
                    { "description", t.Description },
                    { "input_schema", t.ParametersSchema }
                }).ToArray();
            }

            var headers = new Dictionary<string, string> { { "anthropic-version", "2023-06-01" } };
            if (!string.IsNullOrWhiteSpace(apiKey)) headers["x-api-key"] = apiKey;
            var resp = ModelProviderFactory.PostJson(endpoint, headers, req);

            var result = new ModelTurnResult();
            var content = resp.ContainsKey("content") ? resp["content"] as object[] : null;
            if (content == null) throw new InvalidDataException("Claude 响应缺少 content 数组。");

            var textBuf = new StringBuilder();
            foreach (var item in content)
            {
                var blk = item as Dictionary<string, object>;
                if (blk == null || !blk.ContainsKey("type")) continue;
                var type = Convert.ToString(blk["type"]);
                if (type == "text" && blk.ContainsKey("text"))
                    textBuf.Append(Convert.ToString(blk["text"]));
                else if (type == "tool_use")
                {
                    result.ToolCalls.Add(new ModelToolCall
                    {
                        Id = blk.ContainsKey("id") ? Convert.ToString(blk["id"]) : "toolu_0",
                        Name = blk.ContainsKey("name") ? Convert.ToString(blk["name"]) : "",
                        Arguments = blk.ContainsKey("input") && blk["input"] is Dictionary<string, object>
                            ? (Dictionary<string, object>)blk["input"]
                            : new Dictionary<string, object>()
                    });
                }
            }
            result.Text = textBuf.ToString().Trim();
            return result;
        }
    }
}
