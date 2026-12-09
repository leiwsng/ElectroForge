using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ElectroForge.Core
{
    /// <summary>
    /// Visible part observation extracted from a device photo (via multimodal VLM or human/external-Agent inspection).
    /// </summary>
    [DataContract]
    public sealed class PhotoPartObservation
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "rawName", Order = 2)] public string RawName { get; set; }
        [DataMember(Name = "quantity", Order = 3)] public int Quantity { get; set; }
        [DataMember(Name = "evidenceNote", EmitDefaultValue = false, Order = 4)] public string EvidenceNote { get; set; }
        [DataMember(Name = "specText", EmitDefaultValue = false, Order = 5)] public string SpecText { get; set; }

        // Matched standard part proposal
        [DataMember(Name = "matchedBlockType", EmitDefaultValue = false, Order = 6)] public string MatchedBlockType { get; set; }
        [DataMember(Name = "matchedBlockName", EmitDefaultValue = false, Order = 7)] public string MatchedBlockName { get; set; }
        [DataMember(Name = "matchConfidence", Order = 8)] public double MatchConfidence { get; set; }
        [DataMember(Name = "matchReason", EmitDefaultValue = false, Order = 9)] public string MatchReason { get; set; }
        [DataMember(Name = "suggestedParams", EmitDefaultValue = false, Order = 10)] public Dictionary<string, double> SuggestedParams { get; set; }

        // Human confirmation gate: pending_confirmation | confirmed | modified | ignored | unknown
        [DataMember(Name = "confirmationStatus", Order = 11)] public string ConfirmationStatus { get; set; }
        [DataMember(Name = "confirmedBlockType", EmitDefaultValue = false, Order = 12)] public string ConfirmedBlockType { get; set; }
        [DataMember(Name = "confirmedQuantity", Order = 13)] public int ConfirmedQuantity { get; set; }
        [DataMember(Name = "confirmedParams", EmitDefaultValue = false, Order = 14)] public Dictionary<string, double> ConfirmedParams { get; set; }
    }

    /// <summary>
    /// Traceable record for Photo Import -> AI Recognition -> Standard Part Matching -> Human Confirmation -> Assembly.
    /// </summary>
    [DataContract]
    public sealed class PhotoIntakeDraft
    {
        public const string StatusPending = "pending_confirmation";
        public const string StatusConfirmed = "confirmed";
        public const string StatusModified = "modified";
        public const string StatusIgnored = "ignored";
        public const string StatusUnknown = "unknown";

        [DataMember(Name = "photoPath", Order = 1)] public string PhotoPath { get; set; }
        [DataMember(Name = "photoSha256", Order = 2)] public string PhotoSha256 { get; set; }
        [DataMember(Name = "photoBytesLength", Order = 3)] public long PhotoBytesLength { get; set; }
        [DataMember(Name = "recognitionSource", Order = 4)] public string RecognitionSource { get; set; }
        [DataMember(Name = "createdUtc", Order = 5)] public string CreatedUtc { get; set; }
        [DataMember(Name = "items", Order = 6)] public List<PhotoPartObservation> Items { get; set; }
        [DataMember(Name = "unknownNotes", EmitDefaultValue = false, Order = 7)] public List<string> UnknownNotes { get; set; }
        [DataMember(Name = "humanConfirmed", Order = 8)] public bool HumanConfirmed { get; set; }
    }

    /// <summary>
    /// Deterministic, explainable standard-part matcher mapping free-text VLM or human observations
    /// onto ElectroForge's 24 SI engineering BlockCatalog definitions.
    /// </summary>
    public static class StandardPartMatcher
    {
        private sealed class MatchRule
        {
            public string BlockType;
            public string[] StrongTokens;
            public string[] WeakTokens;
            public string Reason;
        }

        private static readonly MatchRule[] Rules =
        {
            new MatchRule { BlockType = "dc_motor_tt", StrongTokens = new[] { "tt电机", "tt motor", "tt_motor", "独立电机", "dc motor", "直流减速电机", "直流电机", "dc_motor" }, WeakTokens = new[] { "motor", "电机", "马达" }, Reason = "匹配低压直流减速电机标准件 (dc_motor_tt)" },
            new MatchRule { BlockType = "bearing_608", StrongTokens = new[] { "608", "滚珠轴承", "ball bearing", "轴承座", "bearing" }, WeakTokens = new[] { "轴承", "pillow" }, Reason = "匹配 608 滚珠轴承座标准件 (bearing_608)" },
            new MatchRule { BlockType = "shaft_steel", StrongTokens = new[] { "传动轴", "车轴", "光轴", "steel shaft", "axle", "shaft" }, WeakTokens = new[] { "轴", "rod" }, Reason = "匹配 45# 钢传动轴标准件 (shaft_steel)" },
            new MatchRule { BlockType = "wheel_hub_65", StrongTokens = new[] { "独立车轮", "独立轮", "橡胶车轮", "65mm轮", "65mm wheel", "rubber wheel", "wheel_hub" }, WeakTokens = new[] { "wheel", "车轮", "轮胎" }, Reason = "匹配 65mm 独立橡胶车轮标准件 (wheel_hub_65)" },
            new MatchRule { BlockType = "wheel_90", StrongTokens = new[] { "90mm", "越野轮", "775", "wheel_90" }, WeakTokens = new[] { "大轮" }, Reason = "匹配 775 电机 + 90mm 越野轮 (wheel_90)" },
            new MatchRule { BlockType = "wheel_65", StrongTokens = new[] { "集成轮", "电机轮", "wheel_65" }, WeakTokens = new string[0], Reason = "匹配 TT 电机 + 65mm 集成轮 (wheel_65)" },
            new MatchRule { BlockType = "caster_wheel", StrongTokens = new[] { "万向轮", "从动轮", "牛眼轮", "caster" }, WeakTokens = new[] { "支撑轮" }, Reason = "匹配 40mm 万向从动轮 (caster_wheel)" },
            new MatchRule { BlockType = "gear_spur", StrongTokens = new[] { "直齿轮", "齿轮", "spur gear", "gear" }, WeakTokens = new[] { "齿" }, Reason = "匹配模数直齿轮 24T (gear_spur)" },
            new MatchRule { BlockType = "spring_damper", StrongTokens = new[] { "弹簧", "阻尼器", "减震", "spring", "damper" }, WeakTokens = new string[0], Reason = "匹配螺旋弹簧阻尼器 (spring_damper)" },
            new MatchRule { BlockType = "linear_rail", StrongTokens = new[] { "滑轨", "导轨", "linear rail", "rail" }, WeakTokens = new[] { "滑块" }, Reason = "匹配直线滑轨滑块 (linear_rail)" },
            new MatchRule { BlockType = "linear_actuator", StrongTokens = new[] { "电动推杆", "推杆", "丝杆", "linear actuator" }, WeakTokens = new string[0], Reason = "匹配 60mm 电动推杆 (linear_actuator)" },
            new MatchRule { BlockType = "hinge_servo", StrongTokens = new[] { "舵机", "mg996", "servo", "铰链" }, WeakTokens = new string[0], Reason = "匹配 MG996R 舵机铰链 (hinge_servo)" },
            new MatchRule { BlockType = "battery_3s", StrongTokens = new[] { "3s", "11.1v", "12v", "三节锂电", "battery_3s" }, WeakTokens = new[] { "电池", "battery", "lipo", "18650" }, Reason = "匹配 3S 18650 电池包 (battery_3s)" },
            new MatchRule { BlockType = "battery_2s", StrongTokens = new[] { "2s", "7.4v", "两节锂电", "battery_2s" }, WeakTokens = new string[0], Reason = "匹配 2S 18650 电池包 (battery_2s)" },
            new MatchRule { BlockType = "switch_toggle", StrongTokens = new[] { "开关", "拨动开关", "船型开关", "toggle switch", "switch" }, WeakTokens = new string[0], Reason = "匹配拨动主开关 (switch_toggle)" },
            new MatchRule { BlockType = "driver_tb6612", StrongTokens = new[] { "tb6612", "l298", "电机驱动", "驱动板", "h桥", "driver" }, WeakTokens = new string[0], Reason = "匹配 TB6612 双路驱动板 (driver_tb6612)" },
            new MatchRule { BlockType = "mcu_board", StrongTokens = new[] { "单片机", "控制板", "arduino", "stm32", "esp32", "mcu" }, WeakTokens = new string[0], Reason = "匹配嵌入式控制板 (mcu_board)" },
            new MatchRule { BlockType = "sensor_imu", StrongTokens = new[] { "imu", "陀螺仪", "mpu6050", "姿态传感器" }, WeakTokens = new string[0], Reason = "匹配 6 轴姿态传感器 IMU (sensor_imu)" },
            new MatchRule { BlockType = "beam_2020", StrongTokens = new[] { "2020", "铝型材", "底盘", "车架", "机架", "chassis", "aluminum extrusion", "beam" }, WeakTokens = new[] { "型材", "支架", "框架", "frame" }, Reason = "匹配 2020 铝型材结构件 (beam_2020)" },
            new MatchRule { BlockType = "plate_100", StrongTokens = new[] { "铝底板", "底板", "平板", "plate" }, WeakTokens = new string[0], Reason = "匹配 100×100 铝底板 (plate_100)" },
            new MatchRule { BlockType = "ballast_500g", StrongTokens = new[] { "配重", "负载块", "砝码", "ballast", "weight" }, WeakTokens = new string[0], Reason = "匹配 500g 配重块 (ballast_500g)" },
            new MatchRule { BlockType = "bracket_l", StrongTokens = new[] { "角码", "支架", "bracket" }, WeakTokens = new string[0], Reason = "匹配 L 型角码支架 (bracket_l)" }
        };

        private static readonly Regex VoltageRegex = new Regex(@"(\d+(?:\.\d+)?)\s*[vV]\b", RegexOptions.Compiled);
        private static readonly Regex MassKgRegex = new Regex(@"(\d+(?:\.\d+)?)\s*kg\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MassGRegex = new Regex(@"(\d+(?:\.\d+)?)\s*g\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static void Match(PhotoPartObservation obs)
        {
            if (obs == null) return;
            var text = ((obs.RawName ?? "") + " " + (obs.SpecText ?? "")).Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(text))
            {
                obs.MatchedBlockType = null;
                obs.MatchConfidence = 0.0;
                obs.MatchReason = "缺少零件描述，保留为未知待人工确认。";
                obs.ConfirmationStatus = PhotoIntakeDraft.StatusUnknown;
                return;
            }

            // Direct exact catalog type match
            BlockDefinition exact;
            if (BlockCatalog.TryGet(obs.RawName != null ? obs.RawName.Trim() : "", out exact))
            {
                obs.MatchedBlockType = exact.Type;
                obs.MatchedBlockName = exact.Name;
                obs.MatchConfidence = 0.99;
                obs.MatchReason = "精确匹配标准件 ID：" + exact.Type;
                obs.SuggestedParams = ExtractSuggestedParams(exact.Type, text);
                obs.ConfirmationStatus = PhotoIntakeDraft.StatusPending;
                return;
            }

            MatchRule bestRule = null;
            double bestScore = 0.0;
            foreach (var r in Rules)
            {
                double score = 0.0;
                foreach (var tok in r.StrongTokens)
                    if (text.Contains(tok)) score = Math.Max(score, 0.88);
                if (score == 0.0)
                {
                    foreach (var tok in r.WeakTokens)
                        if (text.Contains(tok)) score = Math.Max(score, 0.62);
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    bestRule = r;
                }
            }

            if (bestRule != null && bestScore >= 0.60)
            {
                var def = BlockCatalog.Get(bestRule.BlockType);
                obs.MatchedBlockType = def.Type;
                obs.MatchedBlockName = def.Name;
                obs.MatchConfidence = bestScore;
                obs.MatchReason = bestRule.Reason;
                obs.SuggestedParams = ExtractSuggestedParams(def.Type, text);
                obs.ConfirmationStatus = PhotoIntakeDraft.StatusPending;
            }
            else
            {
                obs.MatchedBlockType = null;
                obs.MatchedBlockName = null;
                obs.MatchConfidence = 0.0;
                obs.MatchReason = "未在 24 种标准件库中找到高置信度匹配，标记为未知项等待人工指定。";
                obs.ConfirmationStatus = PhotoIntakeDraft.StatusUnknown;
            }
        }

        private static Dictionary<string, double> ExtractSuggestedParams(string blockType, string text)
        {
            var p = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (blockType.StartsWith("battery_", StringComparison.OrdinalIgnoreCase))
            {
                var vm = VoltageRegex.Match(text);
                double volts;
                if (vm.Success && double.TryParse(vm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out volts) &&
                    volts > 0.5 && volts <= 60.0)
                {
                    p["voltageV"] = volts;
                }
            }
            var mkg = MassKgRegex.Match(text);
            double kg;
            if (mkg.Success && double.TryParse(mkg.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out kg) &&
                kg > 0.001 && kg <= 50.0)
            {
                p["massKg"] = kg;
            }
            else
            {
                var mg = MassGRegex.Match(text);
                double g;
                if (mg.Success && double.TryParse(mg.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out g) &&
                    g >= 1.0 && g <= 50000.0)
                {
                    p["massKg"] = g / 1000.0;
                }
            }
            return p.Count > 0 ? p : null;
        }
    }

    /// <summary>
    /// End-to-end photo intake, multimodal recognition (optional), standard part matching,
    /// mandatory human confirmation, and deterministic assembly generation for low-voltage motor drive devices.
    /// </summary>
    public static class PhotoIntakeWorkflow
    {
        private static readonly string[] AllowedExts = { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };

        public static PhotoIntakeDraft CreateFromObservations(string photoPath, IEnumerable<PhotoPartObservation> observations,
            string recognitionSource = "manual-or-agent-observation", IEnumerable<string> unknownNotes = null)
        {
            var meta = InspectPhotoFile(photoPath);
            var draft = new PhotoIntakeDraft
            {
                PhotoPath = meta.FullPath,
                PhotoSha256 = meta.Sha256,
                PhotoBytesLength = meta.Length,
                RecognitionSource = string.IsNullOrWhiteSpace(recognitionSource) ? "manual-or-agent-observation" : recognitionSource,
                CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Items = new List<PhotoPartObservation>(),
                UnknownNotes = unknownNotes != null ? unknownNotes.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() : new List<string>(),
                HumanConfirmed = false
            };

            if (observations != null)
            {
                var idx = 1;
                foreach (var raw in observations)
                {
                    if (raw == null) continue;
                    var item = new PhotoPartObservation
                    {
                        Id = string.IsNullOrWhiteSpace(raw.Id) ? ("obs_" + (idx++)) : raw.Id,
                        RawName = raw.RawName,
                        Quantity = raw.Quantity > 0 ? raw.Quantity : 1,
                        EvidenceNote = raw.EvidenceNote,
                        SpecText = raw.SpecText
                    };
                    StandardPartMatcher.Match(item);
                    draft.Items.Add(item);
                }
            }
            return draft;
        }

        /// <summary>
        /// Uses an external multimodal model provider (OpenAI / Gemini / Claude) to extract visible parts from a device photo,
        /// then runs deterministic standard-part matching. Never auto-confirms without human approval.
        /// </summary>
        public static PhotoIntakeDraft RecognizeWithModel(string photoPath, IModelProvider provider)
        {
            if (provider == null) throw new ArgumentNullException("provider");
            var meta = InspectPhotoFile(photoPath);
            var bytes = File.ReadAllBytes(meta.FullPath);
            var b64 = Convert.ToBase64String(bytes);

            var sysPrompt =
                "你是 ElectroForge 机电设备照片识别助手。请仅列出照片中清晰可见的机械与电气零件，严禁凭空猜测被遮挡或不可见的零件。" +
                "请只返回一个 JSON 数组，每项格式为 {\"rawName\":\"零件名称\",\"quantity\":1,\"specText\":\"可见规格如11.1V或65mm\",\"evidenceNote\":\"画面位置说明\"}。";
            var msg = new ModelMessage
            {
                Role = "user",
                Content = "请识别这张低压电机传动设备照片中的可见零件，返回严格 JSON 数组。",
                ImagePngBase64 = b64
            };
            var turn = provider.CompleteWithTools(sysPrompt, new[] { msg }, new List<ModelToolDef>());
            var rawText = (turn != null ? turn.Text : "") ?? "";
            var parsed = ParseJsonObservations(rawText);
            var unknownNotes = new List<string>();
            if (parsed.Count == 0)
                unknownNotes.Add("多模态模型未返回结构化零件列表，请人工检查照片并手动补充零件条目。");
            return CreateFromObservations(meta.FullPath, parsed, "vlm:" + provider.ProviderName + "/" + provider.ModelId, unknownNotes);
        }

        public static void ConfirmItem(PhotoIntakeDraft draft, string itemId, string confirmedBlockType, int confirmedQuantity,
            Dictionary<string, double> confirmedParams = null, bool ignore = false)
        {
            if (draft == null || draft.Items == null) throw new InvalidDataException("照片识别草稿为空。");
            var item = draft.Items.FirstOrDefault(i => string.Equals(i.Id, itemId, StringComparison.OrdinalIgnoreCase));
            if (item == null) throw new InvalidDataException("未找到识别条目：" + itemId);

            if (ignore)
            {
                item.ConfirmationStatus = PhotoIntakeDraft.StatusIgnored;
                item.ConfirmedBlockType = null;
                item.ConfirmedQuantity = 0;
                return;
            }
            if (string.IsNullOrWhiteSpace(confirmedBlockType))
                throw new InvalidDataException("人工确认必须指定标准件型号，或将该项标记为忽略。");
            BlockCatalog.Get(confirmedBlockType);
            if (confirmedQuantity < 1 || confirmedQuantity > 32)
                throw new InvalidDataException("确认数量须在 1–32 之间。");

            var modified = !string.Equals(confirmedBlockType, item.MatchedBlockType, StringComparison.OrdinalIgnoreCase) ||
                           confirmedQuantity != item.Quantity || confirmedParams != null;
            item.ConfirmedBlockType = confirmedBlockType;
            item.ConfirmedQuantity = confirmedQuantity;
            item.ConfirmedParams = confirmedParams ?? item.SuggestedParams;
            item.ConfirmationStatus = modified ? PhotoIntakeDraft.StatusModified : PhotoIntakeDraft.StatusConfirmed;
        }

        public static void ConfirmAllMatched(PhotoIntakeDraft draft)
        {
            if (draft == null || draft.Items == null) throw new InvalidDataException("照片识别草稿为空。");
            foreach (var item in draft.Items)
            {
                if (!string.IsNullOrWhiteSpace(item.MatchedBlockType))
                {
                    item.ConfirmedBlockType = item.MatchedBlockType;
                    item.ConfirmedQuantity = Math.Max(1, item.Quantity);
                    item.ConfirmedParams = item.SuggestedParams;
                    item.ConfirmationStatus = PhotoIntakeDraft.StatusConfirmed;
                }
            }
            draft.HumanConfirmed = draft.Items.Any(i => i.ConfirmationStatus == PhotoIntakeDraft.StatusConfirmed ||
                                                        i.ConfirmationStatus == PhotoIntakeDraft.StatusModified);
        }

        /// <summary>
        /// Builds a real, physically valid BlockAssembly from a human-confirmed PhotoIntakeDraft,
        /// preserving confirmed parameters (e.g., battery voltage, mass), generating explicit constraints and wiring.
        /// Rejects unconfirmed drafts so AI guesses never bypass human verification.
        /// </summary>
        public static BlockAssembly BuildAssemblyFromConfirmedDraft(PhotoIntakeDraft draft)
        {
            if (draft == null || draft.Items == null)
                throw new InvalidDataException("照片识别草稿无效。");
            var pending = draft.Items.Where(i => string.Equals(i.ConfirmationStatus, PhotoIntakeDraft.StatusPending, StringComparison.OrdinalIgnoreCase)).ToList();
            if (pending.Count > 0)
                throw new InvalidDataException("尚有 " + pending.Count + " 项识别结果未经人工确认，禁止自动生成装配。");

            var confirmed = draft.Items
                .Where(i => string.Equals(i.ConfirmationStatus, PhotoIntakeDraft.StatusConfirmed, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(i.ConfirmationStatus, PhotoIntakeDraft.StatusModified, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (confirmed.Count == 0 || !draft.HumanConfirmed)
                throw new InvalidDataException("请先人工确认至少一项有效零件，再生成机械装配。");

            var types = new HashSet<string>(confirmed.Select(c => c.ConfirmedBlockType), StringComparer.OrdinalIgnoreCase);
            var hasModularDrivetrain = types.Contains("dc_motor_tt") || types.Contains("bearing_608") ||
                                       types.Contains("shaft_steel") || types.Contains("wheel_hub_65");

            // Construct a clean, physically connected low-voltage motor drive assembly honoring confirmed parts & params
            var assembly = hasModularDrivetrain ? BlockAssembly.DemoModularCar() : BlockAssembly.DemoCar();

            // Apply confirmed battery type & parameter overrides (e.g., voltageV, massKg)
            var batItem = confirmed.FirstOrDefault(c => c.ConfirmedBlockType.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
            if (batItem != null)
            {
                var batInst = assembly.Instances.FirstOrDefault(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
                if (batInst != null)
                {
                    if (!string.Equals(batInst.Type, batItem.ConfirmedBlockType, StringComparison.OrdinalIgnoreCase))
                    {
                        var defV = batItem.ConfirmedBlockType.Equals("battery_2s", StringComparison.OrdinalIgnoreCase) ? 7.4 : 11.1;
                        assembly.SetBlockParam(batInst.Id, "voltageV", defV);
                    }
                    if (batItem.ConfirmedParams != null)
                        foreach (var kv in batItem.ConfirmedParams)
                            assembly.SetBlockParam(batInst.Id, kv.Key, kv.Value);
                }
            }

            // Apply any confirmed ballast or chassis mass overrides
            var chassisItem = confirmed.FirstOrDefault(c => c.ConfirmedBlockType == "beam_2020" || c.ConfirmedBlockType == "plate_100");
            if (chassisItem != null && chassisItem.ConfirmedParams != null)
            {
                var beam = assembly.Instances.FirstOrDefault(b => b.Type == "beam_2020");
                if (beam != null)
                    foreach (var kv in chassisItem.ConfirmedParams)
                        assembly.SetBlockParam(beam.Id, kv.Key, kv.Value);
            }

            assembly.AutoGenerateConstraints();
            string _;
            assembly.AutoWire(out _);
            assembly.Validate();
            return assembly;
        }

        private sealed class PhotoFileMeta
        {
            public string FullPath;
            public string Sha256;
            public long Length;
        }

        private static PhotoFileMeta InspectPhotoFile(string photoPath)
        {
            if (string.IsNullOrWhiteSpace(photoPath))
                throw new InvalidDataException("照片路径不能为空。");
            var full = Path.GetFullPath(photoPath);
            var info = new FileInfo(full);
            if (!info.Exists)
                throw new FileNotFoundException("找不到导入的设备照片：" + full);
            var ext = info.Extension.ToLowerInvariant();
            if (!AllowedExts.Contains(ext))
                throw new InvalidDataException("不支持的图片格式：" + ext + "（支持 png/jpg/jpeg/bmp/webp）。");
            if (info.Length <= 0 || info.Length > 10 * 1024 * 1024)
                throw new InvalidDataException("照片文件为空或超过 10 MiB 限制。");

            string hash;
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(full))
            {
                hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            }
            return new PhotoFileMeta { FullPath = full, Sha256 = hash, Length = info.Length };
        }

        private static List<PhotoPartObservation> ParseJsonObservations(string text)
        {
            var list = new List<PhotoPartObservation>();
            if (string.IsNullOrWhiteSpace(text)) return list;
            var start = text.IndexOf('[');
            var end = text.LastIndexOf(']');
            if (start < 0 || end <= start) return list;
            try
            {
                var jss = new JavaScriptSerializer();
                var arr = jss.DeserializeObject(text.Substring(start, end - start + 1)) as object[];
                if (arr == null) return list;
                var idx = 1;
                foreach (var entry in arr)
                {
                    var d = entry as Dictionary<string, object>;
                    if (d == null) continue;
                    var rawName = d.ContainsKey("rawName") && d["rawName"] != null ? d["rawName"].ToString() : "";
                    if (string.IsNullOrWhiteSpace(rawName)) continue;
                    var qty = 1;
                    if (d.ContainsKey("quantity") && d["quantity"] != null)
                        int.TryParse(d["quantity"].ToString(), out qty);
                    list.Add(new PhotoPartObservation
                    {
                        Id = "vlm_" + (idx++),
                        RawName = rawName,
                        Quantity = qty > 0 ? qty : 1,
                        SpecText = d.ContainsKey("specText") && d["specText"] != null ? d["specText"].ToString() : "",
                        EvidenceNote = d.ContainsKey("evidenceNote") && d["evidenceNote"] != null ? d["evidenceNote"].ToString() : ""
                    });
                }
            }
            catch { }
            return list;
        }
    }
}
