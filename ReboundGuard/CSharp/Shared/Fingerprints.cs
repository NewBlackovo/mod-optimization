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

        // Raw IL hash first (cheap); otherwise the token-independent semantic fingerprint,
        // which is how client builds are audited offline from LuaCs's publicized assembly.
        internal static bool Matches(MethodBase method, IReadOnlyCollection<string> accepted) =>
            method != null && (Contains(accepted, Of(method)) || Contains(accepted, SemanticFingerprint.Of(method)));

        // Farseer + XNA math assemblies, as used by the offline closure fingerprints.
        internal static bool MatchesClosure(MethodBase root, IReadOnlyCollection<string> accepted)
        {
            if (root == null) return false;
            var within = new List<Assembly>();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name;
                if (name == "Farseer.NetStandard" || name == "XNATypes") within.Add(assembly);
            }
            return Contains(accepted, SemanticFingerprint.OfClosure(root, within));
        }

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
            "S0C0319E5620F0934C279BD0AF69C0F4E3ACCA6A03E8D6E55065A5868B840D9D3", // semantic (client/server 1.15.33.2)
            "S2098782143E539E7D7CC2F456B275492251B1CC5B5DF1058E0B2E303412484E6", // semantic (client/server 1.15.33.2)
        };
        internal static readonly string[] ContainerPredicate =
        {
            "D702388C2578DF22C533E43FCB7F575BE99FF9912D96F20BEC93CF15A113A877",
            "2BC8BC87560F357FA9B09040B366F659ED3C0940A15C6DE85F2DF8146AE8F60B",
            "99355D503EB5EE74AA56A1CBF5780642EAF18B0295AB4C3522F2B3DB314CACB8",
            "A61EF600411056D0A3CD1E117EB824338E2A95BFF0FB3682832A5DAE4C3557E1",
            "S2C3FB90CD010DB65BECE97D9ED7B2E24BD10E3C4F23C18B1CB0068C6E9CDB36A", // semantic (client/server 1.15.33.2)
        };
        // UpgradeManager.SanityCheckUpgrades and the callees whose results UpgradeSanityFastPath
        // reuses (semantic, 1.15.33.2; server reads GameMain.GameSession as a field, the client
        // through its getter - otherwise identical IL).
        internal static readonly string[] UpgradeSanityCheck =
        {
            "SE9D344B7D62F24939D0DA5A652692F4E45CE91454F95B4D6D6DD833BF6C2AE64", // server (Windows build)
            "S6B58812C7EEBA6C0BF0998FF00F31405804643ABF1B3C5ABC6EA23CA2D8B69DF", // server (Linux build: fewer temporaries, same instructions)
            "S0796AFDAF9B181BBCE0019C32D560D53E4C049A92C05F496075FB4E8AE51BDCF", // client (Windows)
            "SB16759E1A0ABBBC38710E0EBEB2BC69F1F13B4CAFA9484215EA7503ECE361944", // client (Linux build: only local slot numbering differs)
        };
        internal static readonly string[] UpgradeTryFix = { "S4AB2F0079311440F3E24301B029C8CBC25B14B62D3969364AF1BA16226417854" };
        internal static readonly string[] UpgradeCanBeApplied =
        {
            "SF0F7F9A5FECAF4DAF4EC339BD41A918AF698633898D9440891CB6E186F59CEE6", // Windows server/client
            "S3BA61C6B9E7CAECE3A78993A23AAABE0CA2B170FC42BC3A383ADEF43B613BC6A", // Linux server
        };
        internal static readonly string[] UpgradeGetMaxLevel =
        {
            "S2C3D03E11BD170A43EE719F8C02B309632A5A17D9D3DDAA6BB052C744427AAE4", // server
            "SBC438C3DD534CFEA6EC81FF9592E11240CCA88007EA5D7D950189E77CF499D52", // client
        };
        internal static readonly string[] UpgradeRealLevel = { "S73E459E45D1F07210FC7FF9B9CFD7E9DAD98E09ADBAB284060734E274C70877B" };
        // Monster AI target priority (CharacterParams.AIParams), identical on 1.15.33.2 and 1.15.34.1, server and client.
        internal static readonly string[] AiHighestPriorityByCharacter = { "SD306485A12B501F903DFEFDB0163241BC73340C75F7E881A982C874E14E90A77" };
        internal static readonly string[] AiGetTargetsByCharacter = { "SDF998ED8024004A97A635A6598A17BB0218BF4B5FFBB2AF7345683BAB6026706" };
        internal static readonly string[] AiHighestPriorityByTags = { "S1C1B3058959FBA021325913372B8A85940E23D8AA4477DB2EB2A80DFB7746834" };
        // WearingItems.Where(w => w.IsActive). 1.15.38.1 only renumbered the generated delegate.
        internal static readonly string[] LimbActiveWearingItems =
        {
            "S58D225B710DA1E6EFE5451AB2E698A70824451952D8ED7EBA9A755BB8F29A4F6", // 1.15.33.2
            "SECF84AF53F15736B649FD2F9858B22ACD889A6EA8754EC5FB5381F634763B4E3", // 1.15.38.1
            "BBFD61F19B09E56EDCFBB986439FE1CE4369263AB1DE063D076818E11EC97655", // 1.15.38.1 Windows Barotrauma raw IL
            "2D2B6DAF5C158C0534011A8EB2E1F4D9953210EB765BCA396765A5388A5D90BB", // 1.15.38.1 Mac Barotrauma raw IL
        };
        internal static readonly string[] ItemPositionUpdateInterval = { "S700A3FAA3F23F1B73CAEB98E1D327E79C2C60466716579F59B8035F0DB32A7F7" }; // 1.15.33.2 server (Windows/Linux)
        internal static readonly string[] ItemPositionUpdateIntervalGetter = { "S46D661BB64CF8FDF5DBD4B2BF3456F3DB5C6269AD896B328B219EA5A2D9F7041" }; // auto-property getter
        // Audited: the list from GetInGameEditableProperties(true)/GetProperties<Editable>() is only read
        // (get_Count and the None() lookup). Server and client IL are identical apart from closure numbering.
        internal static readonly string[] WritePropertyChange =
        {
            "S386697CBCBC27167B9621EBE97FE2758A4AD27437F1F034E4B6E5646618B964F", // 1.15.33.2 Windows/Linux server
            "SEDB6BA74367490E43C767D11F3C14DA40D2BA2CE562F2CA7457C49EF39C32CA0", // 1.15.33.2 client
            "SAC33AE55DC81D6F7EBD10C500F2F0570DA1ADD80A065DED02BB9A6532E7909C8", // 1.15.38.1 DedicatedServer
            "S1141CD8F393CCECB975C904FC7397229E0284CC1C1B3EB3658A28F028FC8B918", // 1.15.38.1 Barotrauma
            "B7F6F0CF2A1ED864B781981F55B6BC3F040496FA222FE3FA14B81A21721AAB3D", // 1.15.38.1 Windows Barotrauma raw IL
            "67C9D7181AAF2F9E28E1B5FB859B00F956C538BAD28D6FA0D8D23FB61C1208CF", // 1.15.38.1 Windows DedicatedServer raw IL
            "2FE70D64ED68ADFDBD8E8DC0317EFACA8D764A1E541ADE49D4D4104B666858BA", // 1.15.38.1 Mac Barotrauma raw IL
            "29D83C15B67D14D6389E70981592E13D9B5DABBFA44BDFD7FC66CA6E619A0B42", // 1.15.38.1 Mac DedicatedServer raw IL
        };
        internal static readonly string[] GetInGameEditableProperties =
        {
            "SED854B1D6BB7831CC39FD7756DB829203016E87BF9540E5727C03FA1A754ADE5", // 1.15.33.2 Windows/Linux server
            "S96D3D19A530BC175D2D26E6409044D685E8ED3C521BC87019D83E12B7C6B4C47", // 1.15.33.2 client
            "SABBCD18D92A1E581D15CB93178DEA9C50D1E6D7214F307E10AA5DA74F1D64E19", // 1.15.38.1 DedicatedServer
            "S2A2AABCB784F960F268ABC205341FD5DE5014E99E890E00D2D70ABED33099068", // 1.15.38.1 Barotrauma
            "ADCEE32DE822564FECF8AC6E1FBA7400B677158A30223221465F51A520425A0A", // 1.15.38.1 Windows Barotrauma raw IL
            "1FF988C31F11B03ED9FD46D1C5D9DD12FC065D351E270CD5A03F2821EF67CEF4", // 1.15.38.1 Windows DedicatedServer raw IL
            "9B89814E5425F505433B23CF0F1AED927AB152F0F8B61C6FCED0CA9D4FBCC120", // 1.15.38.1 Mac Barotrauma raw IL
            "1FF988C31F11B03ED9FD46D1C5D9DD12FC065D351E270CD5A03F2821EF67CEF4", // 1.15.38.1 Mac DedicatedServer raw IL
        };
        internal static readonly string[] GetEnumRange = { "SED10329B7317E3389385C13DBF15439C13DA1CCFB06C0745A553E0316B0925CE" }; // 1.15.33.2 server (Windows/Linux) and client
        internal static readonly string[] UpgradeFixOnItem = { "S17AADFBC7DF877F919AEC3EBC91BF45B96AB8CF4AA44FB3B2341706F72AB150A" };
        internal static readonly string[] AutoPlacerCanSpawnIn =
        {
            "S28FBDDDA525571AD2A6B8C8DA833403DBAD94F1DBF36001A394F496C49CE8B8F", // 1.15.33.2 Windows server/client
            "SD2620081EA145714B14264CF4A58C697463A0D2B4F27B9087BFC71D894ADB4C5", // 1.15.33.2 Linux server
        };
        internal static readonly string[] EffectApply =
        {
            "C94563530DF28D5407CC0B28E9FCD6D16BC847959CF6859840933943DAC9F133",
            "D3A26786A89A17F5D9B5E6D7BB1874B214796E3F25CA43BD1519B4D97AACD825",
            "DC766CA258FEB973A1E65919B952B154B3B5C9AC52936BB9EDFDB7C754E1C68D",
            "A02204812644BA1CAD147E1CCFF76AD5A2FE8D616D7E6542FBB6A2413E42B675",
            "S4491274F75B2CD5835A435C9DE4669B7BE334E2F9B5F118CC87601A5C867219F", // semantic (client/server 1.15.33.2)
            "S6A436D572FFAE06C458CBFD2F68D75AADBD61D8339DDD1399F59267614D714B6", // semantic (client/server 1.15.33.2)
            "S88742D20BA339ED48E95FDA02C1296B65BD3E72E7EAFB1FF55F5FF2D0CA0B512", // semantic (client/server 1.15.33.2)
        };

        // Nearby item index semantics on 1.15 (any overload order): StatusEffect.AddNearbyTargets,
        // the four StatusEffect.IsValidTarget overloads, Item.HasTag(Identifier),
        // Item.HasTag(IEnumerable<Identifier>) and Item.GetTags.
        internal static readonly string[] NearbyIndexSemantics =
        {
            // 1.15.33.2 server win
            "742557930672522FDB24DBBFEC56F2DBD081A3D06AB352D475222E8B83EE9883",
            "F18004C817DE41E51EC108500ABA8AF40CFA8924B2E09BA7864A24308CE1D1AE",
            "1EA67A23B3FD8F577E0B2066BBFF6ECBDCC8AD9C55FFDAC446E3ABDC64A06062",
            "CB3A0D27890471235843943506C5E143A9D913838B93C3F5BF588A73627F7E5C",
            "53E62A4E09B8C80BE276D1008D2C057D91741408C38F99264F25549FCEE1F865",
            "7DF70508E60E29BA3B9A69D047CE2FA69A38D6E313210E698611460CD32E3F39",
            // 1.15.33.2 server linux
            "928E915DBF8D166A2F3E510FFFA0BFBC928602883510938CF0C313855CC0EE33",
            "C5149A0DA0350246DFAD63A33507A75D2B09E8C262E2D82F99445FB8370433DF",
            "478E5DBAEB6F87F9FC4C4950855EAACAC567805333BEA2950C665DDED2B26A5A",
            "4CEF2CDE819DB44D65F26C3653DE30C1B3833CEAB3B81D7874C23BD2BBC16C8C",
            "CA8B8175799B7A3D3922F82EEF8F039AE43FBA1188E04689C70D1ABB05E53D34",
            "8E5D27439546A40BB918EFFBF74ED16D69DF5D70BC1E7958386FA420CF27C7E1",
            // 1.15.33.2 server win + linux (identical)
            "CB2919DD59479095D29F72809FF42554491957180DD62EB727A55EA16DD266D9",
            "77C50B1EAA3E3FDE7295DBA38F2673A0BCC96772760DC2EDBB7E16C7FDB02D97",
            "S01FDB615FBEEC20AF2BEF647574606F8CA643E3BE3C75C8CA4AFE6470030D252", // semantic (client/server 1.15.33.2)
            "S3B76BA39386CFA97536CA25357B578FBBF938D014C0DE06632C9A50EFAF5BE62", // semantic (client/server 1.15.33.2)
            "S11303C85CD3ABA26C1AA5A4493F50B72473A5082BA0FE917A03B7B37D60BA14D", // semantic (client/server 1.15.33.2)
            "S48D396933A314D8971AD1E3F448D89C2EDABBBA073CCAFDAD9FA53D59E40A9EC", // semantic (client/server 1.15.33.2)
            "S64954493E844BA5AC16BE8C01D36B2F0FB49397D9AA34A0031C87CC70B592EE5", // semantic (client/server 1.15.33.2)
            "S8EFF529474CE672E80A441B3725464A69505A1D47C89BC5DC18150828DFEC60F", // semantic (client/server 1.15.33.2)
            "SA389AC4C1C87FE5AE9C2DA17ADDFEB2468882B2E6CC1AC6B6F3E8F0B00A59357", // semantic (client/server 1.15.33.2)
            "S591742685207683CC690B1760AA690B28CDEBE1E733D661EBCC350FD2F3D45D5", // semantic (client/server 1.15.33.2)
            "SDF935E21F0597F33C80774DDF1362B8BEDCB027BBC9219A67F3F907FADCCC2AB", // semantic (client/server 1.15.33.2)
            "S987746EFAA6B8639E42D4883784B329C858FF8337B34D9657F35F49FBC433AFA", // semantic (client/server 1.15.33.2)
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
        // SemanticFingerprint.OfClosure of the Farseer solver entry points (client and server
        // 1.15.33.2 identical): accepts a Farseer build whose solver code is unchanged.
        internal static readonly string[] FarseerSolverClosure =
        {
            "C203DB512BCE09B59BF27A1947EF496C0C9279859BB9398EA991819072B695881",
            "C6F82974491D4D4AF21A99BA9B49071B69062E03F930A65F22C43DCEA8FA8BC11",
            "CDDCBD1053CF927E14BFC4FC43C3A3B4FEC0C8F2779B3A69627BF6C74659AFA2A",
        };

        internal static readonly string[] LuaFactory =
        {
            "FDDE4BAB2C7F247FFAFFCEFF29FC9E60838E7BC8CEC9FD9B48516EDDE3CA30BE",
            "D3CD997DE4AF581816D86F5F6A6E809FAD18B4EB8E3B456B9A92C50A7BBB71B7",
            "F75580569D4AF4C2D30753CCCA54BBFFC76DD44A5EFD3E0BC934C38CB1C23D2A",
            "CD852EB93E71D235BD698AFE705B0915692FDFE8C6506B106A963021787E8E2F",
            "F04A3EEED089199C768650B28E09CED46FB853D2F2B923E9CCB7357BEE973024", // LuaCs 1.0.121 client (win + linux)
            "384ADAE50D24626BEEA58CF0BF8673947E9D54DA799B55107D2D8A71FE788677", // LuaCs 1.0.121 server (win + linux)
            "0FC2CCCECE768F139DAC487052093305D2D2289D59380E4736EC8972702EC884", // LuaCs 1.0.124 client
            "BC1E45188C6CB8299715EA5BA2BFB2B86A1825B2FA2BEB1A570438B39ECC913C", // LuaCs 1.0.124 server
        };
        internal static readonly string[] LuaClearAll =
        {
            "1A598A5252DA28324FDAD98DA2FF72DC33FF2CD373A90C7D1282471DA024B057",
            "A9CEFCABE087A9FCDE7CBCF3A4F3CED4907590FD9545766D1243AB5F83C4D41F",
            "CB432C978A9F7D3C81D2777252A6260494A88B9F8808B7E9794A150BA230F45A",
            "1B62A3FC797DC09F1EBB72F97AE735E6B7D466974BD9F69D752515461046D64A",
            "E4650E6006A0566B333DFB779DC6BDB8B6D5C7141305BBA530E3732AAFCCDA8D", // LuaCs 1.0.124 client
            "E14644FFFDA1328E179FA02A6060615C132E7D5400FE748A6498A9A471077C42", // LuaCs 1.0.124 server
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
            ("5CBC202D9E13CA3B838676C6D1B4536DE0BC42D55C91D1C5E2DDBF34DC5A0C2E", "BF706FFA64FD8994468235AA430B44ED1C5AA3C982C7EC835F55785C8C74EE19", "0F748AD5610E292FDBA09DD7242E4C34382510948DF39FCB120F4889142C4A7D"), // LuaCs 1.0.124 client
            ("8C1E5CFDB83DF75F7A7CE6E38AAE3F370B214C21B629592850EEF58AB0FE84AA", "FA72B4BC346836BAE93FB53121C32B06FBE05511C272A842AD05E8FA10EE0527", "0A4218300BEFEC264F26253DD495E03A2A4F7CF333C530E5F38C06549D94F508"), // LuaCs 1.0.124 server
        };
    }
}
