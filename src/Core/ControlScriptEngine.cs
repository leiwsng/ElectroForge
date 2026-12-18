using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace ElectroForge.Core
{
    /// <summary>
    /// Safe, sandboxed, zero-eval expression &amp; lightweight finite-state-machine evaluator
    /// for 3D electromechanical control blocks (ctrl_script).
    /// Supports variables (in1, in2, in3, t, dt, state, s0..s3, prev, prev2, p0..p2, pi),
    /// arithmetic/logical/comparison/ternary operators, math helpers (min, max, clamp, abs, sin, cos, sqrt, sign, step),
    /// and multi-statement assignments (out = ...; out2 = ...; state = ...; s0 = ...).
    /// Runs deterministically in microseconds at every 2 ms MuJoCo substep.
    /// </summary>
    public static class ControlScriptEngine
    {
        public const int MaxScriptLength = 1024;
        private const int MaxStatements = 16;
        private const int MaxDepth = 24;

        public sealed class ScriptContext
        {
            public double In1;
            public double In2;
            public double In3;
            public double TimeSeconds;
            public double DtSeconds;
            public double State;
            public double S0;
            public double S1;
            public double S2;
            public double S3;
            public double PrevOut;
            public double PrevOut2;
            public double P0;
            public double P1;
            public double P2;
            public double Out;
            public double Out2;
        }

        public static bool Validate(string script, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(script)) return true;
            if (script.Length > MaxScriptLength)
            {
                error = "控制脚本长度超过 " + MaxScriptLength + " 字符上限。";
                return false;
            }
            try
            {
                var ctx = new ScriptContext { DtSeconds = 0.002 };
                Evaluate(script, ctx);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static void Evaluate(string script, ScriptContext ctx)
        {
            if (ctx == null) throw new ArgumentNullException("ctx");
            if (string.IsNullOrWhiteSpace(script))
            {
                ctx.Out = ctx.In1;
                ctx.Out2 = 0.0;
                return;
            }
            if (script.Length > MaxScriptLength)
                throw new InvalidDataException("控制脚本长度超过 " + MaxScriptLength + " 字符上限。");

            var statements = script.Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var count = 0;
            foreach (var rawStmt in statements)
            {
                var stmt = rawStmt.Trim();
                if (stmt.Length == 0 || stmt.StartsWith("//", StringComparison.Ordinal) || stmt.StartsWith("#", StringComparison.Ordinal))
                    continue;
                if (++count > MaxStatements)
                    throw new InvalidDataException("控制脚本最多包含 " + MaxStatements + " 条语句。");

                // Check for assignment: ident = expr (not ==, !=, <=, >=)
                string targetVar = null;
                string exprText = stmt;
                var eqIdx = FindAssignmentEquals(stmt);
                if (eqIdx > 0)
                {
                    targetVar = stmt.Substring(0, eqIdx).Trim().ToLowerInvariant();
                    exprText = stmt.Substring(eqIdx + 1).Trim();
                }

                var parser = new ExprParser(exprText, ctx);
                var val = parser.ParseExpression();
                parser.ExpectEnd();
                if (!Circuit.Finite(val)) val = 0.0;

                if (targetVar == null || targetVar == "out" || targetVar == "out1")
                    ctx.Out = val;
                else if (targetVar == "out2")
                    ctx.Out2 = val;
                else if (targetVar == "state")
                    ctx.State = val;
                else if (targetVar == "s0")
                    ctx.S0 = val;
                else if (targetVar == "s1")
                    ctx.S1 = val;
                else if (targetVar == "s2")
                    ctx.S2 = val;
                else if (targetVar == "s3")
                    ctx.S3 = val;
                else
                    throw new InvalidDataException("控制脚本不支持赋值目标 '" + targetVar + "'（允许：out, out2, state, s0, s1, s2, s3）。");
            }
        }

        private static int FindAssignmentEquals(string stmt)
        {
            var depth = 0;
            for (var i = 0; i < stmt.Length; i++)
            {
                var c = stmt[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && c == '=')
                {
                    var prev = i > 0 ? stmt[i - 1] : '\0';
                    var next = i + 1 < stmt.Length ? stmt[i + 1] : '\0';
                    if (prev != '=' && prev != '!' && prev != '<' && prev != '>' && next != '=')
                        return i;
                }
            }
            return -1;
        }

        private sealed class ExprParser
        {
            private readonly string text;
            private readonly ScriptContext ctx;
            private int pos;
            private int depth;

            public ExprParser(string text, ScriptContext ctx)
            {
                this.text = text ?? "";
                this.ctx = ctx;
            }

            private void SkipWs()
            {
                while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
            }

            public void ExpectEnd()
            {
                SkipWs();
                if (pos < text.Length)
                    throw new InvalidDataException("控制脚本语法错误：意外标记 '" + text.Substring(pos) + "'。");
            }

            private bool Match(string op)
            {
                SkipWs();
                if (pos + op.Length <= text.Length &&
                    string.Compare(text, pos, op, 0, op.Length, StringComparison.Ordinal) == 0)
                {
                    // Avoid matching '=' when '==' or '<' when '<='
                    if (op.Length == 1 && (op[0] == '<' || op[0] == '>' || op[0] == '!' || op[0] == '=') &&
                        pos + 1 < text.Length && text[pos + 1] == '=')
                        return false;
                    if (op.Length == 1 && (op[0] == '&' || op[0] == '|') &&
                        pos + 1 < text.Length && text[pos + 1] == op[0])
                        return false;
                    pos += op.Length;
                    return true;
                }
                return false;
            }

            public double ParseExpression()
            {
                if (++depth > MaxDepth) throw new InvalidDataException("控制脚本表达式嵌套层级过深。");
                try
                {
                    return ParseTernary();
                }
                finally { depth--; }
            }

            private double ParseTernary()
            {
                var cond = ParseOr();
                if (Match("?"))
                {
                    var whenTrue = ParseExpression();
                    if (!Match(":")) throw new InvalidDataException("三元条件表达式缺少 ':'。");
                    var whenFalse = ParseExpression();
                    return Math.Abs(cond) > 1e-12 ? whenTrue : whenFalse;
                }
                return cond;
            }

            private double ParseOr()
            {
                var left = ParseAnd();
                while (Match("||"))
                {
                    var right = ParseAnd();
                    left = (Math.Abs(left) > 1e-12 || Math.Abs(right) > 1e-12) ? 1.0 : 0.0;
                }
                return left;
            }

            private double ParseAnd()
            {
                var left = ParseEquality();
                while (Match("&&"))
                {
                    var right = ParseEquality();
                    left = (Math.Abs(left) > 1e-12 && Math.Abs(right) > 1e-12) ? 1.0 : 0.0;
                }
                return left;
            }

            private double ParseEquality()
            {
                var left = ParseComparison();
                while (true)
                {
                    if (Match("==")) { var r = ParseComparison(); left = Math.Abs(left - r) <= 1e-9 ? 1.0 : 0.0; }
                    else if (Match("!=")) { var r = ParseComparison(); left = Math.Abs(left - r) > 1e-9 ? 1.0 : 0.0; }
                    else break;
                }
                return left;
            }

            private double ParseComparison()
            {
                var left = ParseAdditive();
                while (true)
                {
                    if (Match("<=")) { var r = ParseAdditive(); left = left <= r ? 1.0 : 0.0; }
                    else if (Match(">=")) { var r = ParseAdditive(); left = left >= r ? 1.0 : 0.0; }
                    else if (Match("<")) { var r = ParseAdditive(); left = left < r ? 1.0 : 0.0; }
                    else if (Match(">")) { var r = ParseAdditive(); left = left > r ? 1.0 : 0.0; }
                    else break;
                }
                return left;
            }

            private double ParseAdditive()
            {
                var left = ParseMultiplicative();
                while (true)
                {
                    if (Match("+")) left += ParseMultiplicative();
                    else if (Match("-")) left -= ParseMultiplicative();
                    else break;
                }
                return left;
            }

            private double ParseMultiplicative()
            {
                var left = ParseUnary();
                while (true)
                {
                    if (Match("*")) left *= ParseUnary();
                    else if (Match("/"))
                    {
                        var r = ParseUnary();
                        left = Math.Abs(r) > 1e-12 ? left / r : 0.0;
                    }
                    else break;
                }
                return left;
            }

            private double ParseUnary()
            {
                if (Match("-")) return -ParseUnary();
                if (Match("+")) return ParseUnary();
                if (Match("!")) return Math.Abs(ParseUnary()) <= 1e-12 ? 1.0 : 0.0;
                return ParsePrimary();
            }

            private double ParsePrimary()
            {
                SkipWs();
                if (pos >= text.Length) throw new InvalidDataException("控制脚本表达式意外结束。");

                if (Match("("))
                {
                    var inner = ParseExpression();
                    if (!Match(")")) throw new InvalidDataException("控制脚本缺少右括号 ')'。");
                    return inner;
                }

                var c = text[pos];
                if ((c >= '0' && c <= '9') || c == '.')
                {
                    var start = pos;
                    while (pos < text.Length && ((text[pos] >= '0' && text[pos] <= '9') || text[pos] == '.')) pos++;
                    if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                    {
                        pos++;
                        if (pos < text.Length && (text[pos] == '+' || text[pos] == '-')) pos++;
                        while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                    }
                    double num;
                    var slice = text.Substring(start, pos - start);
                    if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out num))
                        throw new InvalidDataException("控制脚本数字无效：" + slice);
                    return num;
                }

                if (char.IsLetter(c) || c == '_')
                {
                    var start = pos;
                    while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos++;
                    var ident = text.Substring(start, pos - start).ToLowerInvariant();
                    if (Match("("))
                    {
                        var args = new List<double>();
                        if (!Match(")"))
                        {
                            do
                            {
                                args.Add(ParseExpression());
                            } while (Match(","));
                            if (!Match(")")) throw new InvalidDataException("函数 " + ident + " 缺少右括号 ')'。");
                        }
                        return EvalFunction(ident, args);
                    }
                    return ResolveVariable(ident);
                }

                throw new InvalidDataException("控制脚本包含非法字符 '" + c + "'。");
            }

            private double ResolveVariable(string name)
            {
                switch (name)
                {
                    case "in1": return ctx.In1;
                    case "in2": return ctx.In2;
                    case "in3": return ctx.In3;
                    case "t": return ctx.TimeSeconds;
                    case "dt": return ctx.DtSeconds;
                    case "state": return ctx.State;
                    case "s0": return ctx.S0;
                    case "s1": return ctx.S1;
                    case "s2": return ctx.S2;
                    case "s3": return ctx.S3;
                    case "prev": return ctx.PrevOut;
                    case "prev2": return ctx.PrevOut2;
                    case "out":
                    case "out1": return ctx.Out;
                    case "out2": return ctx.Out2;
                    case "p0": return ctx.P0;
                    case "p1": return ctx.P1;
                    case "p2": return ctx.P2;
                    case "pi": return Math.PI;
                    case "true": return 1.0;
                    case "false": return 0.0;
                    default:
                        throw new InvalidDataException("控制脚本未知变量 '" + name + "'（支持 in1..in3, t, dt, state, s0..s3, prev, prev2, out, out2, p0..p2, pi）。");
                }
            }

            private static double EvalFunction(string name, List<double> args)
            {
                switch (name)
                {
                    case "abs":
                        RequireArgs(name, args, 1);
                        return Math.Abs(args[0]);
                    case "sin":
                        RequireArgs(name, args, 1);
                        return Math.Sin(args[0]);
                    case "cos":
                        RequireArgs(name, args, 1);
                        return Math.Cos(args[0]);
                    case "sqrt":
                        RequireArgs(name, args, 1);
                        return args[0] >= 0 ? Math.Sqrt(args[0]) : 0.0;
                    case "sign":
                        RequireArgs(name, args, 1);
                        return Math.Sign(args[0]);
                    case "min":
                        RequireArgs(name, args, 2);
                        return Math.Min(args[0], args[1]);
                    case "max":
                        RequireArgs(name, args, 2);
                        return Math.Max(args[0], args[1]);
                    case "step":
                        RequireArgs(name, args, 2);
                        return args[0] >= args[1] ? 1.0 : 0.0;
                    case "clamp":
                        RequireArgs(name, args, 3);
                        return Math.Max(args[1], Math.Min(args[2], args[0]));
                    default:
                        throw new InvalidDataException("控制脚本未知函数 '" + name + "'（支持 abs, sin, cos, sqrt, sign, min, max, clamp, step）。");
                }
            }

            private static void RequireArgs(string name, List<double> args, int expected)
            {
                if (args.Count != expected)
                    throw new InvalidDataException("函数 " + name + " 需要 " + expected + " 个参数，实际传入 " + args.Count + " 个。");
            }
        }
    }
}
