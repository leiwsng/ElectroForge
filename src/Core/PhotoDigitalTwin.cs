using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class PhotoPinAnnotation
    {
        [DataMember(Name = "number", Order = 1)] public int Number { get; set; }
        [DataMember(Name = "normX", Order = 2)] public double NormX { get; set; }
        [DataMember(Name = "normY", Order = 3)] public double NormY { get; set; }
        [DataMember(Name = "label", Order = 4)] public string Label { get; set; }
        [DataMember(Name = "mappedBlockId", EmitDefaultValue = false, Order = 5)] public string MappedBlockId { get; set; }
        [DataMember(Name = "mappedTerminal", EmitDefaultValue = false, Order = 6)] public string MappedTerminal { get; set; }
    }

    [DataContract]
    public sealed class PhotoOcclusionRegion
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "normX", Order = 2)] public double NormX { get; set; }
        [DataMember(Name = "normY", Order = 3)] public double NormY { get; set; }
        [DataMember(Name = "normW", Order = 4)] public double NormW { get; set; }
        [DataMember(Name = "normH", Order = 5)] public double NormH { get; set; }
        [DataMember(Name = "reason", Order = 6)] public string Reason { get; set; }
    }

    [DataContract]
    public sealed class PhotoVisibleConnection
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "fromBlockId", Order = 2)] public string FromBlockId { get; set; }
        [DataMember(Name = "fromTerminal", Order = 3)] public string FromTerminal { get; set; }
        [DataMember(Name = "toBlockId", Order = 4)] public string ToBlockId { get; set; }
        [DataMember(Name = "toTerminal", Order = 5)] public string ToTerminal { get; set; }
        [DataMember(Name = "isOccluded", Order = 6)] public bool IsOccluded { get; set; }
        [DataMember(Name = "confirmedAbsent", Order = 7)] public bool ConfirmedAbsent { get; set; }
        [DataMember(Name = "note", EmitDefaultValue = false, Order = 8)] public string Note { get; set; }
    }

    /// <summary>
    /// E1 Photo annotation document: preserves original local photo path/hash, numbered pins,
    /// occlusion regions, visible A-B connections, and offline-by-default upload consent boundary.
    /// </summary>
    [DataContract]
    public sealed class PhotoAnnotationDocument
    {
        [DataMember(Name = "originalPhotoPath", EmitDefaultValue = false, Order = 1)] public string OriginalPhotoPath { get; set; }
        [DataMember(Name = "photoSha256", EmitDefaultValue = false, Order = 2)] public string PhotoSha256 { get; set; }
        [DataMember(Name = "allowExternalUpload", Order = 3)] public bool AllowExternalUpload { get; set; }
        [DataMember(Name = "pins", Order = 4)] public List<PhotoPinAnnotation> Pins { get; set; }
        [DataMember(Name = "occlusions", Order = 5)] public List<PhotoOcclusionRegion> Occlusions { get; set; }
        [DataMember(Name = "visibleConnections", Order = 6)] public List<PhotoVisibleConnection> VisibleConnections { get; set; }

        public static PhotoAnnotationDocument Create(string photoPath = null, string sha256 = null)
        {
            return new PhotoAnnotationDocument
            {
                OriginalPhotoPath = photoPath,
                PhotoSha256 = sha256,
                AllowExternalUpload = false,
                Pins = new List<PhotoPinAnnotation>(),
                Occlusions = new List<PhotoOcclusionRegion>(),
                VisibleConnections = new List<PhotoVisibleConnection>()
            };
        }
    }

    [DataContract]
    public sealed class WiringReconciliationItem
    {
        [DataMember(Name = "status", Order = 1)] public string Status { get; set; } // consistent | discrepancy | occluded_insufficient
        [DataMember(Name = "endpointA", Order = 2)] public string EndpointA { get; set; }
        [DataMember(Name = "endpointB", Order = 3)] public string EndpointB { get; set; }
        [DataMember(Name = "summary", Order = 4)] public string Summary { get; set; }
    }

    [DataContract]
    public sealed class WiringReconciliationReport
    {
        [DataMember(Name = "consistentCount", Order = 1)] public int ConsistentCount { get; set; }
        [DataMember(Name = "discrepancyCount", Order = 2)] public int DiscrepancyCount { get; set; }
        [DataMember(Name = "occludedInsufficientCount", Order = 3)] public int OccludedInsufficientCount { get; set; }
        [DataMember(Name = "items", Order = 4)] public List<WiringReconciliationItem> Items { get; set; }
        [DataMember(Name = "summary", Order = 5)] public string Summary { get; set; }
    }

    /// <summary>
    /// E3 Reconciles human-confirmed visible photo connections against schematic/assembly wiring.
    /// Enforces engineering honesty: unseen or occluded wires are classified as "occluded_insufficient",
    /// NEVER falsely diagnosed as an open circuit.
    /// </summary>
    public static class WiringReconciliationEngine
    {
        public static WiringReconciliationReport Reconcile(BlockAssembly assembly, PhotoAnnotationDocument doc)
        {
            var wires = assembly != null && assembly.Wires != null ? assembly.Wires : new List<BlockWire>();
            var obsList = doc != null && doc.VisibleConnections != null ? doc.VisibleConnections : new List<PhotoVisibleConnection>();
            var hasOcclusions = doc != null && doc.Occlusions != null && doc.Occlusions.Count > 0;
            var blockLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (assembly != null && assembly.Instances != null)
            {
                foreach (var b in assembly.Instances)
                    blockLabels[b.Id] = !string.IsNullOrWhiteSpace(b.Label) ? b.Label : (b.Designator ?? b.Type ?? b.Id);
            }

            Func<string, string, string> fmtEnd = (id, term) =>
            {
                string lbl;
                var name = blockLabels.TryGetValue(id ?? "", out lbl) ? lbl : (id ?? "?");
                return name + "." + (term ?? "?");
            };

            Func<string, string, string, string, string> edgeKey = (aId, aT, bId, bT) =>
            {
                var p1 = (aId ?? "").Trim().ToLowerInvariant() + ":" + (aT ?? "").Trim().ToLowerInvariant();
                var p2 = (bId ?? "").Trim().ToLowerInvariant() + ":" + (bT ?? "").Trim().ToLowerInvariant();
                return string.CompareOrdinal(p1, p2) <= 0 ? p1 + "<->" + p2 : p2 + "<->" + p1;
            };

            var expectedByKey = new Dictionary<string, BlockWire>(StringComparer.Ordinal);
            foreach (var w in wires)
            {
                var k = edgeKey(w.FromBlockId, w.FromTerminal, w.ToBlockId, w.ToTerminal);
                if (!expectedByKey.ContainsKey(k)) expectedByKey[k] = w;
            }

            var items = new List<WiringReconciliationItem>();
            var matchedExpected = new HashSet<string>(StringComparer.Ordinal);

            foreach (var obs in obsList)
            {
                var k = edgeKey(obs.FromBlockId, obs.FromTerminal, obs.ToBlockId, obs.ToTerminal);
                var epA = fmtEnd(obs.FromBlockId, obs.FromTerminal);
                var epB = fmtEnd(obs.ToBlockId, obs.ToTerminal);

                if (obs.IsOccluded)
                {
                    matchedExpected.Add(k);
                    items.Add(new WiringReconciliationItem
                    {
                        Status = "occluded_insufficient",
                        EndpointA = epA,
                        EndpointB = epB,
                        Summary = "被遮挡/证据不足：照片中该路径被遮挡，不可直接判为断路，需人工目视或万用表通断档复核。"
                    });
                    continue;
                }

                if (expectedByKey.ContainsKey(k))
                {
                    matchedExpected.Add(k);
                    if (obs.ConfirmedAbsent)
                    {
                        items.Add(new WiringReconciliationItem
                        {
                            Status = "discrepancy",
                            EndpointA = epA,
                            EndpointB = epB,
                            Summary = "存在差异：图纸要求连接，但照片清晰无遮挡区域经人工确认未接此导线。"
                        });
                    }
                    else
                    {
                        items.Add(new WiringReconciliationItem
                        {
                            Status = "consistent",
                            EndpointA = epA,
                            EndpointB = epB,
                            Summary = "图纸一致：照片可见直连关系与原理图/装配接线吻合。"
                        });
                    }
                }
                else if (!obs.ConfirmedAbsent)
                {
                    items.Add(new WiringReconciliationItem
                    {
                        Status = "discrepancy",
                        EndpointA = epA,
                        EndpointB = epB,
                        Summary = "存在差异：照片中人工确认存在直连导线，但当前原理图/装配网表中无此连接（可能错接或未同步图纸）。"
                    });
                }
            }

            // Any schematic wire not explicitly observed in the photo MUST be classified as occluded/insufficient, NEVER open-circuit.
            foreach (var kv in expectedByKey)
            {
                if (matchedExpected.Contains(kv.Key)) continue;
                var w = kv.Value;
                items.Add(new WiringReconciliationItem
                {
                    Status = "occluded_insufficient",
                    EndpointA = fmtEnd(w.FromBlockId, w.FromTerminal),
                    EndpointB = fmtEnd(w.ToBlockId, w.ToTerminal),
                    Summary = hasOcclusions
                        ? "被遮挡/证据不足：照片未标注该导线且存在遮挡区，不得仅凭照片判为断路。"
                        : "证据不足：照片未直接拍到此导线连接，不可直接判为断路，请补充视角或表计复测。"
                });
            }

            int consistent = items.Count(i => i.Status == "consistent");
            int discrepancy = items.Count(i => i.Status == "discrepancy");
            int occluded = items.Count(i => i.Status == "occluded_insufficient");

            return new WiringReconciliationReport
            {
                ConsistentCount = consistent,
                DiscrepancyCount = discrepancy,
                OccludedInsufficientCount = occluded,
                Items = items,
                Summary = string.Format(CultureInfo.InvariantCulture,
                    "接线核对完成：图纸一致 {0} 条 · 存在差异 {1} 条 · 被遮挡/证据不足 {2} 条（不可见导线不直接判为断路）。",
                    consistent, discrepancy, occluded)
            };
        }

        /// <summary>
        /// Formats a 4-section provenance report strictly separating Human Observation, Model Inference,
        /// Measured Readings, and Physics Simulation Results.
        /// </summary>
        public static string FormatProvenanceReport(
            PhotoAnnotationDocument annotations,
            PhotoIntakeDraft intakeDraft,
            WiringReconciliationReport reconciliation,
            IList<EmMeasurementSample> measurements,
            EmDiagnosisReport diagnosis)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# ElectroForge 照片数字孪生与实测故障诊断报告");
            sb.AppendLine();

            sb.AppendLine("## 1. 人工观察（Human Observation）");
            sb.AppendLine("- 本地原图：" + (annotations != null && !string.IsNullOrWhiteSpace(annotations.OriginalPhotoPath) ? annotations.OriginalPhotoPath : "未绑定"));
            sb.AppendLine("- 外部上传授权：" + (annotations != null && annotations.AllowExternalUpload ? "已由人工显式授权" : "默认完全本地离线（未上传任何外部模型）"));
            sb.AppendLine(string.Format(inv, "- 编号标注点：{0} 个 · 遮挡区域：{1} 处 · 可见连接标注：{2} 条",
                annotations != null && annotations.Pins != null ? annotations.Pins.Count : 0,
                annotations != null && annotations.Occlusions != null ? annotations.Occlusions.Count : 0,
                annotations != null && annotations.VisibleConnections != null ? annotations.VisibleConnections.Count : 0));
            if (reconciliation != null)
                sb.AppendLine("- 接线核对结论：" + reconciliation.Summary);

            sb.AppendLine();
            sb.AppendLine("## 2. 模型推测（Model Inference）");
            if (intakeDraft != null && intakeDraft.Items != null && intakeDraft.Items.Count > 0)
            {
                foreach (var item in intakeDraft.Items)
                    sb.AppendLine(string.Format(inv, "- {0} ×{1} → 建议标准件 `{2}`（置信度 {3:0.##}，人工状态：{4}）",
                        item.RawName, item.Quantity, item.MatchedBlockType ?? "unknown", item.MatchConfidence, item.ConfirmationStatus));
            }
            else
            {
                sb.AppendLine("- 未调用外部多模态推测，全部标准件与接线均由本地人工确认。");
            }

            sb.AppendLine();
            sb.AppendLine("## 3. 实测读数（Measured Readings）");
            if (measurements != null && measurements.Count > 0)
            {
                foreach (var m in measurements.Take(12))
                    sb.AppendLine(string.Format(inv, "- `{0}` @ t={1} s: {2:0.####} {3} (±{4:0.####})",
                        m.Signal, m.TimeSeconds.HasValue ? m.TimeSeconds.Value.ToString("0.###", inv) : "稳态", m.Value, m.Unit ?? "", m.Tolerance));
            }
            else
            {
                sb.AppendLine("- 尚未导入实测 CSV 数据。");
            }

            sb.AppendLine();
            sb.AppendLine("## 4. 仿真结果（Physics Simulation Results）");
            if (diagnosis != null)
            {
                sb.AppendLine("- 求解器：" + diagnosis.SolverInfo);
                sb.AppendLine("- 诊断解释：" + diagnosis.Interpretation);
                if (diagnosis.Candidates != null)
                {
                    foreach (var c in diagnosis.Candidates.Take(3))
                        sb.AppendLine(string.Format(inv, "- 候选「{0}」(`{1}`)：归一化残差 {2:0.00}，仿真终值 X={3:0.000} m, I={4:0.00} A, Vbus={5:0.00} V",
                            c.Label, c.FaultId, c.Score, c.SimulatedFinalX, c.SimulatedFinalCurrentAmps, c.SimulatedBusVolts));
                }
            }
            else
            {
                sb.AppendLine("- 尚未运行联合仿真诊断。");
            }

            return sb.ToString();
        }
    }

    [DataContract]
    public sealed class EmEvalSampleResult
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "split", Order = 2)] public string Split { get; set; } // synthetic_clean | synthetic_jittered
        [DataMember(Name = "groundTruth", Order = 3)] public string GroundTruth { get; set; } // baseline | <faultId> | ambiguous
        [DataMember(Name = "predictedTop", Order = 4)] public string PredictedTop { get; set; }
        [DataMember(Name = "isAmbiguous", Order = 5)] public bool IsAmbiguous { get; set; }
        [DataMember(Name = "isInsufficientData", Order = 6)] public bool IsInsufficientData { get; set; }
        [DataMember(Name = "matched", Order = 7)] public bool Matched { get; set; }
        [DataMember(Name = "wallMs", Order = 8)] public double WallMs { get; set; }
    }

    [DataContract]
    public sealed class EmDiagnosisEvalSummary
    {
        [DataMember(Name = "totalSamples", Order = 1)] public int TotalSamples { get; set; }
        [DataMember(Name = "dataOrigin", Order = 2)] public string DataOrigin { get; set; }
        [DataMember(Name = "syntheticCleanCount", Order = 3)] public int SyntheticCleanCount { get; set; }
        [DataMember(Name = "syntheticJitteredCount", Order = 4)] public int SyntheticJitteredCount { get; set; }
        [DataMember(Name = "falsePositiveRate", Order = 5)] public double FalsePositiveRate { get; set; }
        [DataMember(Name = "falseNegativeRate", Order = 6)] public double FalseNegativeRate { get; set; }
        [DataMember(Name = "ambiguousPromptRate", Order = 7)] public double AmbiguousPromptRate { get; set; }
        [DataMember(Name = "faultTop1Accuracy", Order = 8)] public double FaultTop1Accuracy { get; set; }
        [DataMember(Name = "syntheticCleanAccuracy", Order = 9)] public double SyntheticCleanAccuracy { get; set; }
        [DataMember(Name = "syntheticJitteredAccuracy", Order = 10)] public double SyntheticJitteredAccuracy { get; set; }
        [DataMember(Name = "totalWallMs", Order = 11)] public double TotalWallMs { get; set; }
        [DataMember(Name = "results", Order = 12)] public List<EmEvalSampleResult> Results { get; set; }
    }

    /// <summary>
    /// E4 20-sample synthetic electromechanical fault diagnosis benchmark:
    /// separates clean synthetic vs jitter-perturbed synthetic samples (all generated from real MuJoCo + electrical
    /// reference rollouts; does not claim real physical field measurements) and reports false positive rate,
    /// false negative rate, top-1 fault accuracy, and ambiguous/insufficient-data prompt rate.
    /// </summary>
    public static class EmDiagnosisBenchmark
    {
        private static readonly string[] FaultIds =
        {
            "battery_undervoltage",
            "battery_high_internal_r",
            "motor_winding_degraded",
            "bearing_high_friction",
            "chassis_overload",
            "power_open_circuit"
        };

        public static EmDiagnosisEvalSummary Run20SampleEvaluation()
        {
            var totalSw = Stopwatch.StartNew();
            var baseline = BlockAssembly.DemoCar();
            var results = new List<EmEvalSampleResult>(20);

            // Pre-simulate ground-truth reference traces using real MuJoCo + electrical coupling
            var refTraces = new Dictionary<string, SimFrame>(StringComparer.OrdinalIgnoreCase);
            refTraces["baseline"] = RunReferenceEndFrame(baseline, true);
            foreach (var fid in FaultIds)
            {
                var mutated = ApplyGroundTruthFault(baseline.Copy(), fid);
                refTraces[fid] = RunReferenceEndFrame(mutated, fid != "power_open_circuit");
            }

            // 1. 4 healthy baseline samples (2 clean synthetic + 2 jittered synthetic) -> tests False Positive Rate
            var healthyNoise = new[]
            {
                Tuple.Create("E4-01", "synthetic_clean", 0.00, 0.00, 0.00, 0.00),
                Tuple.Create("E4-02", "synthetic_clean", 0.04, -0.02, 0.004, 0.002),
                Tuple.Create("E4-03", "synthetic_jittered", -0.08, 0.03, -0.006, -0.004),
                Tuple.Create("E4-04", "synthetic_jittered", 0.06, -0.04, 0.005, 0.003)
            };
            foreach (var h in healthyNoise)
            {
                var samples = BuildSamplesFromFrame(refTraces["baseline"], h.Item3, h.Item4, h.Item5, h.Item6);
                results.Add(EvalOne(h.Item1, h.Item2, "baseline", baseline, samples));
            }

            // 2. 12 single-fault samples across all 6 templates (6 clean synthetic + 6 jittered synthetic)
            int idx = 5;
            for (var i = 0; i < FaultIds.Length; i++)
            {
                var fid = FaultIds[i];
                var fr = refTraces[fid];
                // Clean synthetic sample
                var s1 = BuildSamplesFromFrame(fr, 0.0, 0.0, 0.0, 0.0);
                results.Add(EvalOne("E4-" + idx.ToString("00", CultureInfo.InvariantCulture), "synthetic_clean", fid, baseline, s1));
                idx++;
                // Synthetic sample with simulated meter jitter
                var s2 = BuildSamplesFromFrame(fr, 0.05 * (i % 2 == 0 ? 1 : -1), 0.02, 0.004, 0.002);
                results.Add(EvalOne("E4-" + idx.ToString("00", CultureInfo.InvariantCulture), "synthetic_jittered", fid, baseline, s2));
                idx++;
            }

            // 3. 4 ambiguous / single-signal samples (2 clean synthetic + 2 jittered synthetic) -> tests Ambiguous/Insufficient Prompt Rate
            var ambigCases = new[]
            {
                Tuple.Create("E4-17", "synthetic_clean", "vbus_v", refTraces["battery_undervoltage"].BusVolts, "V", 0.35),
                Tuple.Create("E4-18", "synthetic_clean", "speed_m_s", refTraces["bearing_high_friction"].SpeedMps, "m/s", 0.04),
                Tuple.Create("E4-19", "synthetic_jittered", "current_a", refTraces["motor_winding_degraded"].TotalCurrentAmps, "A", 0.15),
                Tuple.Create("E4-20", "synthetic_jittered", "x_m", FrameX(refTraces["chassis_overload"]), "m", 0.03)
            };
            foreach (var a in ambigCases)
            {
                var single = new List<EmMeasurementSample>
                {
                    new EmMeasurementSample { Signal = a.Item3, TimeSeconds = 0.6, Value = a.Item4, Unit = a.Item5, Tolerance = a.Item6 }
                };
                results.Add(EvalOne(a.Item1, a.Item2, "ambiguous", baseline, single));
            }

            totalSw.Stop();

            var healthyRes = results.Where(r => r.GroundTruth == "baseline").ToList();
            var faultRes = results.Where(r => r.GroundTruth != "baseline" && r.GroundTruth != "ambiguous").ToList();
            var ambigRes = results.Where(r => r.GroundTruth == "ambiguous").ToList();
            var cleanRes = results.Where(r => r.Split == "synthetic_clean").ToList();
            var jitterRes = results.Where(r => r.Split == "synthetic_jittered").ToList();

            double fpr = healthyRes.Count > 0 ? (double)healthyRes.Count(r => !r.Matched) / healthyRes.Count : 0.0;
            double fnr = faultRes.Count > 0 ? (double)faultRes.Count(r => r.PredictedTop == "baseline") / faultRes.Count : 0.0;
            double top1 = faultRes.Count > 0 ? (double)faultRes.Count(r => r.Matched) / faultRes.Count : 0.0;
            double ambigRate = ambigRes.Count > 0 ? (double)ambigRes.Count(r => r.Matched) / ambigRes.Count : 0.0;

            return new EmDiagnosisEvalSummary
            {
                TotalSamples = results.Count,
                DataOrigin = "synthetic_simulation_only",
                SyntheticCleanCount = cleanRes.Count,
                SyntheticJitteredCount = jitterRes.Count,
                FalsePositiveRate = Math.Round(fpr, 4),
                FalseNegativeRate = Math.Round(fnr, 4),
                AmbiguousPromptRate = Math.Round(ambigRate, 4),
                FaultTop1Accuracy = Math.Round(top1, 4),
                SyntheticCleanAccuracy = Math.Round((double)cleanRes.Count(r => r.Matched) / Math.Max(1, cleanRes.Count), 4),
                SyntheticJitteredAccuracy = Math.Round((double)jitterRes.Count(r => r.Matched) / Math.Max(1, jitterRes.Count), 4),
                TotalWallMs = Math.Round(totalSw.Elapsed.TotalMilliseconds, 2),
                Results = results
            };
        }

        private static EmEvalSampleResult EvalOne(
            string id,
            string split,
            string groundTruth,
            BlockAssembly baseline,
            IList<EmMeasurementSample> samples)
        {
            var sw = Stopwatch.StartNew();
            var rep = ElectromechanicalDiagnosis.Evaluate(baseline, samples, "eval_" + id, split, 1.0, 0.0, 0.6);
            sw.Stop();

            bool matched;
            if (groundTruth == "ambiguous")
                matched = rep.IsAmbiguous || rep.IsInsufficientData;
            else
                matched = string.Equals(rep.TopFaultId, groundTruth, StringComparison.OrdinalIgnoreCase);

            return new EmEvalSampleResult
            {
                Id = id,
                Split = split,
                GroundTruth = groundTruth,
                PredictedTop = rep.TopFaultId,
                IsAmbiguous = rep.IsAmbiguous,
                IsInsufficientData = rep.IsInsufficientData,
                Matched = matched,
                WallMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2)
            };
        }

        private static SimFrame RunReferenceEndFrame(BlockAssembly asm, bool powerOn)
        {
            var plan = asm.CompilePlan("e4_ref");
            using (var sess = MuJoCoRuntime.CreateSession(plan))
            {
                SimFrame last = null;
                int steps = 38; // ~0.608 s (38 * 8 * 0.002)
                for (var i = 0; i < steps; i++)
                    last = sess.StepCoupled(asm, 1.0, 0.0, powerOn, 8, false);
                return last;
            }
        }

        private static double FrameX(SimFrame f)
        {
            return f != null && f.Poses != null && f.Poses.Length > 0 ? f.Poses[0].X : 0.0;
        }

        private static List<EmMeasurementSample> BuildSamplesFromFrame(SimFrame f, double dv, double di, double ds, double dx)
        {
            var t = Math.Min(0.6, f.TimeSeconds);
            return new List<EmMeasurementSample>
            {
                new EmMeasurementSample { Signal = "vbus_v", TimeSeconds = t, Value = Math.Max(0, f.BusVolts + dv), Unit = "V", Tolerance = 0.35 },
                new EmMeasurementSample { Signal = "current_a", TimeSeconds = t, Value = Math.Max(0, f.TotalCurrentAmps + di), Unit = "A", Tolerance = 0.15 },
                new EmMeasurementSample { Signal = "speed_m_s", TimeSeconds = t, Value = Math.Max(0, f.SpeedMps + ds), Unit = "m/s", Tolerance = 0.04 },
                new EmMeasurementSample { Signal = "x_m", TimeSeconds = t, Value = FrameX(f) + dx, Unit = "m", Tolerance = 0.03 }
            };
        }

        private static BlockAssembly ApplyGroundTruthFault(BlockAssembly asm, string faultId)
        {
            if (faultId == "battery_undervoltage")
            {
                var bat = asm.Instances.FirstOrDefault(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
                if (bat != null)
                {
                    double v, r;
                    MechanicalPhysicsCalculator.ResolveBatteryParams(asm, out v, out r);
                    asm.SetBlockParam(bat.Id, "voltageV", Math.Max(3.0, v * 0.60));
                }
            }
            else if (faultId == "battery_high_internal_r")
            {
                var bat = asm.Instances.FirstOrDefault(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
                if (bat != null) asm.SetBlockParam(bat.Id, "internalResistanceOhm", 1.8);
            }
            else if (faultId == "motor_winding_degraded")
            {
                foreach (var m in asm.Instances.Where(b => b.Type == "dc_motor_tt" || b.Type == "wheel_65" || b.Type == "wheel_90"))
                {
                    double ra, ke, kt, g, eff, load, maxT;
                    MechanicalPhysicsCalculator.ResolveMotorParams(m, out ra, out ke, out kt, out g, out eff, out load, out maxT);
                    asm.SetBlockParam(m.Id, "armatureResistanceOhm", ra * 2.5);
                }
            }
            else if (faultId == "bearing_high_friction")
            {
                foreach (var w in asm.Instances.Where(b => b.Type == "wheel_hub_65" || b.Type == "wheel_65" || b.Type == "wheel_90"))
                    asm.SetBlockParam(w.Id, "loadTorqueNm", 0.045);
            }
            else if (faultId == "chassis_overload")
            {
                var beam = asm.Instances.FirstOrDefault(b => b.Type == "beam_2020" || b.Type == "plate_100");
                if (beam != null) asm.SetBlockParam(beam.Id, "massKg", 2.55);
            }
            return asm;
        }
    }
}
