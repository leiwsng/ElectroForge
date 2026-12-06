namespace ElectroForge.Core
{
    internal static class DiodeModels
    {
        internal const string Note = "型号二极管使用 ElectroForge 近似模型，数值用于设计演示。";

        internal static string Parameters(Part part)
        {
            switch (part.Kind)
            {
                case Circuit.Led: return "Is=" + Circuit.Number(part.Value) + " N=2 Rs=2";
                case Circuit.SwitchingDiode: return "Is=4n N=1.9 Rs=0.6 Cjo=4p Tt=4n Bv=100 Ibv=100u";
                case Circuit.RectifierDiode: return "Is=8n N=1.9 Rs=0.07 Cjo=15p Tt=2u Bv=1000 Ibv=10u";
                case Circuit.SchottkyDiode: return "Is=2u N=1.1 Rs=0.08 Cjo=100p Eg=0.69 Bv=40 Ibv=1m";
                case Circuit.ZenerDiode: return "Is=2n N=1.7 Rs=4 Cjo=100p Bv=5.1 Ibv=5m";
                default: throw new System.ArgumentException("未知二极管模型。");
            }
        }
    }
}
