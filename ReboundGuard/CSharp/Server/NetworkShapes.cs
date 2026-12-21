using System.Reflection;

namespace ReboundGuard
{
    // Exact alternate bodies for the publicized 1.15.40 Linux server. Match
    // the alternate before FeaturePulse.Match records a terminal mismatch.
    internal static class NetworkShapes
    {
        internal const string SelectorLegacy = "S9B66946D99824349B1D6577556302FA610C702A3E2965F24053A36F6EDED33F2";
        internal const string SelectorWindows = "S6BF24DBEE2C8DB7006DFD260BECDE74CF4D0CD66B8FF72FFFA60EAE645AADF08";

        internal static bool Update(FeaturePulse path, MethodBase method) =>
            Linux11540.Match(method, "S9913B4558104487D064B64A9907F5807D4A575E4808E8CAB5E714F719C480F5F") ||
            path.Match(method, "SBBC1E6500E72AB7E7FC2A3822A01BB298590045DB3C4D69911242D9585082CFF");

        internal static bool SpawnData(MethodBase method) =>
            Linux11540.Match(method, "S981D72CA51635E76703AE29438EEE965497C3AEA0420976561FC14813B0E290D") ||
            NetworkHealth.Payload.Match(method, "SEF1437336833FBC678441FC75C70222F00D232D7ACE4E5344B8C59FB92C52CEC");

        internal static bool HistorySelector(MethodBase method) =>
            Linux11540.Match(method, SelectorLegacy) ||
            NetworkHealth.History.Match(method, SelectorWindows);

        internal static bool AckReader(MethodBase method) =>
            Linux11540.Match(method, "SBFE922E7DACF8AF39789DE96BC2D0EB5E74697FB944642B34DD84E9A184A49D1") ||
            SemanticFingerprint.Of(method) == "S4BB8D5E07BC804E1265D58FD3708C6448A745BB090F584445BF755ED5D9AC9A9";

        internal static bool Ingress(MethodBase method) =>
            Linux11540.Match(method, "S6AFD19C4C97A74575DB0CAB9D81806F90C8E19E696F305A4294DFBC6C45244DC") ||
            SemanticFingerprint.Of(method) == "S22683278E20737D132D18B87682B0E026146A4D4C88A2F0BB5C8F0DA64B72788";

        internal static bool Disconnect(MethodBase method, bool capacity)
        {
            // The separate optional pressure guard keeps its original allowlist.
            const string legacy = "S5E7B6DCE9A9ECD708EF1B60FD49E6B74D6C039753FF640484CCD3D633A28174D";
            if (!capacity) return SemanticFingerprint.Of(method) == legacy;
            return Linux11540.Match(method, legacy) ||
                SemanticFingerprint.Of(method) == "S5FD150CB4EFEAD91B983BA7DAD987E7278BC7C2D3073D41B554DDF79400D4308";
        }
    }
}
