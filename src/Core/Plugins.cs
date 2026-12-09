using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace ElectroForge.Core
{
    public interface IElectroForgePlugin
    {
        int ApiVersion { get; }
        string Id { get; }
        void Register(IPluginHost host);
    }

    public interface IProjectFormat
    {
        Project Open(string path);
        void Save(string path, Project project);
    }

    public interface IPluginHost
    {
        void Solver(string name, Func<ISolver> factory);
        void Environment(string name, Func<Conditions, Conditions> transform);
        void Device(string name, Func<DeviceDefinition> factory);
        void AgentTool(string name, Func<Project, string, string> tool);
        void Format(string name, IProjectFormat integratedFormat);
        void View(string name, Func<Project, PluginView> render);
    }

    /// <summary>Optional extended plugin host supporting external physics engines and mechanical/CAD part providers.</summary>
    public interface IPluginHostV2 : IPluginHost
    {
        void PhysicsEngine(string name, Func<IPhysicsEngine> factory);
        void PartProvider(string name, Func<IMechanicalPartProvider> factory);
    }

    public sealed class PluginView
    {
        public IReadOnlyList<string> Rows { get; set; }
        public string XLabel { get; set; }
        public string YUnit { get; set; }
        public List<double> X { get; set; }
        public List<double> Y { get; set; }
    }

    public sealed class PluginRegistry
    {
        private static readonly Regex Identifier = new Regex(@"^[a-z][a-z0-9.-]{0,39}\z");
        private readonly Dictionary<string, Contributions> plugins = new Dictionary<string, Contributions>();

        private sealed class Contributions : IPluginHostV2
        {
            private readonly Dictionary<string, object> handlers = new Dictionary<string, object>();
            private bool sealedRegistry;

            private void Add(string kind, string name, object implementation)
            {
                if (sealedRegistry || string.IsNullOrEmpty(name) || !Identifier.IsMatch(name) || implementation == null)
                    throw new InvalidDataException("插件贡献名称或实现无效。");
                handlers.Add(kind + ":" + name, implementation);
            }

            public void Freeze() { sealedRegistry = true; }
            public bool Empty { get { return handlers.Count == 0; } }
            public void Solver(string name, Func<ISolver> factory) { Add("solver", name, factory); }
            public void Environment(string name, Func<Conditions, Conditions> transform) { Add("environment", name, transform); }
            public void Device(string name, Func<DeviceDefinition> factory) { Add("device", name, factory); }
            public void AgentTool(string name, Func<Project, string, string> tool) { Add("agent", name, tool); }
            public void Format(string name, IProjectFormat integratedFormat) { Add("format", name, integratedFormat); }
            public void View(string name, Func<Project, PluginView> render) { Add("view", name, render); }
            public void PhysicsEngine(string name, Func<IPhysicsEngine> factory) { Add("physics", name, factory); }
            public void PartProvider(string name, Func<IMechanicalPartProvider> factory) { Add("parts", name, factory); }
            public IEnumerable<string> Names(string kind)
            {
                var prefix = kind + ":";
                return handlers.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).Select(key => key.Substring(prefix.Length));
            }
            public object Get(string key) { return handlers[key]; }
        }

        public string Load(string path)
        {
            if (!string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("本地插件使用 .dll 文件。");
            var fullPath = Path.GetFullPath(path);
            var assembly = Assembly.LoadFrom(fullPath);
            var exports = assembly.GetExportedTypes().Where(type => typeof(IElectroForgePlugin).IsAssignableFrom(type) &&
                !type.IsAbstract && !type.IsGenericTypeDefinition).ToArray();
            if (exports.Length != 1) throw new InvalidDataException("插件 DLL 须公开一个 IElectroForgePlugin 实现。");
            return Register((IElectroForgePlugin)Activator.CreateInstance(exports[0]));
        }

        public string Register(IElectroForgePlugin plugin)
        {
            if (plugin == null || plugin.ApiVersion != 1) throw new InvalidDataException("当前支持插件协议 v1。");
            var id = plugin.Id;
            if (string.IsNullOrEmpty(id) || !Identifier.IsMatch(id)) throw new InvalidDataException("插件 ID 无效。");
            if (plugins.ContainsKey(id)) throw new InvalidOperationException("插件已启用：" + id);
            var local = new Contributions();
            plugin.Register(local);
            if (local.Empty) throw new InvalidDataException("插件未提供任何贡献。");
            local.Freeze();
            plugins.Add(id, local);
            return id;
        }

        public string[] Installed() { return plugins.Keys.OrderBy(name => name).ToArray(); }
        public bool Remove(string id) { return plugins.Remove(id); }
        public string[] Names(string kind)
        {
            return plugins.SelectMany(plugin => plugin.Value.Names(kind).Select(name => plugin.Key + ":" + name)).OrderBy(name => name).ToArray();
        }

        public T Resolve<T>(string kind, string name) where T : class
        {
            var fields = name.Split(':');
            Contributions registered;
            if (fields.Length != 2 || !plugins.TryGetValue(fields[0], out registered))
                throw new InvalidDataException("找不到插件贡献：" + name);
            try { return (T)registered.Get(kind + ":" + fields[1]); }
            catch (KeyNotFoundException) { throw new InvalidDataException("找不到插件贡献：" + name); }
        }
    }
}
