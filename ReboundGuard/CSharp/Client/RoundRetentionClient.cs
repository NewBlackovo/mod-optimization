namespace ReboundGuard
{
    internal static partial class RoundRetention
    {
        static partial void ReleaseClient()
        {
            Plugin.Safely("map surfaces", MapGeometry.ReleaseRound);
            Plugin.Safely("light geometry", LightGeometry.ReleaseRound);
            Plugin.Safely("shadow lights", ShadowLights.ReleaseRound);
        }
    }
}
