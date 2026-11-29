using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;

namespace ReboundGuard
{
    // SHA256 of MethodBody.GetILAsByteArray() for audited native methods.
    // 1.13.4.0 values come from the 0.4.0 Windows validation. 1.15.33.2 values were
    // computed from the vanilla Steam dedicated server (app 1026340, Windows and Linux
    // depots) and LuaCsForBarotrauma 1.0.121 (Workshop 2559634234); the source of every
    // listed 1.15 method was compared with 1.13 before it was added here.
    // 1.15 CLIENT game-method hashes are intentionally absent until measured: the
    // startup "method evidence" log lines print them.
    internal static class Fingerprints
    {
        internal static string Of(MethodBase method)
        {
            byte[] bytes = method?.GetMethodBody()?.GetILAsByteArray();
            return bytes == null ? "" : Convert.ToHexString(SHA256.HashData(bytes));
        }

        internal static bool Matches(MethodBase method, IReadOnlyCollection<string> accepted) =>
            method != null && Contains(accepted, Of(method));

        internal static bool Contains(IReadOnlyCollection<string> accepted, string hash)
        {
            foreach (string value in accepted) if (string.Equals(value, hash, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ItemContainer.Update / ShouldApplyEffects / StatusEffect.Apply(..., IReadOnlyList<>, ...)
        internal static readonly string[] ContainerUpdate =
        {
            "F0D3997735C26353D4861439BA94347935B982F695DF44B0AFFE0015ADC50A1F", // 1.13.4.0 client
            "9956365790E2E6FB60BB54F1AE0A6E7CB0460881E25212075CE2EAD45604C012", // 1.13.4.0 server
            "5DB3884778B7282217A2333B31E59BED86B49DC703443F55F3FD251B273696BA", // 1.15.33.2 server win
            "10D8F9E398471DFAD5EFAE25486A9A1EC62DC2DFBD3ABC9D4991332CA395E86B", // 1.15.33.2 server linux
        };
        internal static readonly string[] ContainerPredicate =
        {
            "D702388C2578DF22C533E43FCB7F575BE99FF9912D96F20BEC93CF15A113A877",
            "2BC8BC87560F357FA9B09040B366F659ED3C0940A15C6DE85F2DF8146AE8F60B",
            "99355D503EB5EE74AA56A1CBF5780642EAF18B0295AB4C3522F2B3DB314CACB8",
            "A61EF600411056D0A3CD1E117EB824338E2A95BFF0FB3682832A5DAE4C3557E1",
        };
        internal static readonly string[] EffectApply =
        {
            "C94563530DF28D5407CC0B28E9FCD6D16BC847959CF6859840933943DAC9F133",
            "D3A26786A89A17F5D9B5E6D7BB1874B214796E3F25CA43BD1519B4D97AACD825",
            "DC766CA258FEB973A1E65919B952B154B3B5C9AC52936BB9EDFDB7C754E1C68D",
            "A02204812644BA1CAD147E1CCFF76AD5A2FE8D616D7E6542FBB6A2413E42B675",
        };

        // Farseer.NetStandard.dll. The 1.15 build only changes Settings.AABBExtension
        // (0.1 -> 0.2); ContactSolver.InitializeVelocityConstraints and both
        // SolveVelocityConstraints overloads have byte-identical IL to 1.13.
        internal static readonly string[] FarseerBinary =
        {
            "20851BA49BADF3F9037D887654C3F45018885268D76A0FB7D1099CB059610B44",
            "BD4AADF7604F993700953203571585EDE3E2ACAC01EA9900CD236AA6AF9F9E11",
            "E9F1465F0C1139578831526001A784BA8D8E566E22D189520CAAC560B27FE5BF", // 1.15.33.2 (win + linux server)
        };

        // LuaPatcherService.CreateDynamicHarmonyPatch / ClearAll. Source identical between
        // the archived LuaCs 1.13 fork and the 1.15 plugin; tokens differ per build.
        internal static readonly string[] LuaFactory =
        {
            "FDDE4BAB2C7F247FFAFFCEFF29FC9E60838E7BC8CEC9FD9B48516EDDE3CA30BE",
            "D3CD997DE4AF581816D86F5F6A6E809FAD18B4EB8E3B456B9A92C50A7BBB71B7",
            "F75580569D4AF4C2D30753CCCA54BBFFC76DD44A5EFD3E0BC934C38CB1C23D2A",
            "CD852EB93E71D235BD698AFE705B0915692FDFE8C6506B106A963021787E8E2F",
            "F04A3EEED089199C768650B28E09CED46FB853D2F2B923E9CCB7357BEE973024", // LuaCs 1.0.121 client (win + linux)
            "384ADAE50D24626BEEA58CF0BF8673947E9D54DA799B55107D2D8A71FE788677", // LuaCs 1.0.121 server (win + linux)
        };
        internal static readonly string[] LuaClearAll =
        {
            "1A598A5252DA28324FDAD98DA2FF72DC33FF2CD373A90C7D1282471DA024B057",
            "A9CEFCABE087A9FCDE7CBCF3A4F3CED4907590FD9545766D1243AB5F83C4D41F",
            "CB432C978A9F7D3C81D2777252A6260494A88B9F8808B7E9794A150BA230F45A",
            "1B62A3FC797DC09F1EBB72F97AE735E6B7D466974BD9F69D752515461046D64A",
        };

        // AssemblyLoader.AssemblyReferences getter, iterator MoveNext, iterator Dispose.
        internal static readonly (string Getter, string Move, string Dispose)[] ReferenceIterator =
        {
            ("1E32B9D8EAFC563B3CFC28B66492E50EFF2C85B1E38CFBAFBA00365958933095", "56513853E098403628ACF56B223D7D60F6AA166713D866D2EDD470AA2098CC5A", "FB38E821D118062141EBF7B486D125A1499972F4196FBBEF7276987032236EF6"),
            ("1E32B9D8EAFC563B3CFC28B66492E50EFF2C85B1E38CFBAFBA00365958933095", "56513853E098403628ACF56B223D7D60F6AA166713D866D2EDD470AA2098CC5A", "CEF37D46058E50D6A2B248D1794E3C56CC35F1328A902C90F2BA50A03EFCF8B8"),
            ("7F911CC19640736421A1C8AB1E2ACC93C73EE536497CC475489C81D07648DB50", "3C9BF56EFDC0505877864F43E3D31955DE3AF886E5A40B882847C55B0F472D6F", "FB38E821D118062141EBF7B486D125A1499972F4196FBBEF7276987032236EF6"),
            ("7F911CC19640736421A1C8AB1E2ACC93C73EE536497CC475489C81D07648DB50", "3C9BF56EFDC0505877864F43E3D31955DE3AF886E5A40B882847C55B0F472D6F", "CEF37D46058E50D6A2B248D1794E3C56CC35F1328A902C90F2BA50A03EFCF8B8"),
            // LuaCs 1.0.121 client / server (win + linux)
            ("ED5599D2AA632902B9466859C486BD61B1F8C69D37425DE9A1CD683C89763CED", "7DBBB53D459333C16706EBF02C8577E47798A1CCF037B4CE317F9865437C24B9", "0FEDCDEB2B073E02CCEC0AE053863A87B569F431455D5153519C278BA01C19A2"),
            ("B39E9A1A996C5D4D51B859781AEDE773FCCF69DB45BEE3444EF9C191B77C0EBA", "035CDDA355B45BDFC1B756A116696CBD4CEEAE50363E03FE0205C1BF54786461", "679B82C2A3E2B398BC6370B5C71F3F3E9C24A9946DC10D00BFDD9E95583B071A"),
        };
    }
}
