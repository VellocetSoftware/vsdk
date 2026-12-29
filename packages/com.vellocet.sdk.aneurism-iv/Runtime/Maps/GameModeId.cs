using System;

namespace Vellocet.Sdk.Aneurism
{
    public enum GameModeId
    {
        Nightmare,
        Crackdown,
        GunGame
    }

    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public static class MapGameMode
    {
        public static readonly System.Collections.Generic.IReadOnlyList<ModeDescriptor> Descriptors =
            Array.AsReadOnly(new[]
            {
                new ModeDescriptor("nightmare", "Nightmare", "mode.nightmare", "nm"),
                new ModeDescriptor("crackdown", "Crackdown", "mode.crackdown", "cd"),
                new ModeDescriptor("gungame", "Gun Game", "mode.gungame", "gg")
            });

        public static bool TryResolve(string mapName, out GameModeId mode)
        {
            mode = default;
            if (!ModeCatalog.TryResolveMapMode(mapName, out _)) return false;
            for (var index = 0; index < Descriptors.Count; index++)
                if (mapName.StartsWith(Descriptors[index].MapIdPrefix + "_", StringComparison.Ordinal))
                {
                    mode = (GameModeId)index;
                    return true;
                }

            // Custom modes use the networked arena prefab. The server selects
            // the approved rules by the original map prefix, independently of this prefab.
            mode = GameModeId.GunGame;
            return true;
        }

        public static string CanonicalId(GameModeId mode) => Descriptors[(int)mode].Id;

        public static GameModeId Resolve(string mapName) => TryResolve(mapName, out var mode) ? mode :
            throw new ArgumentException($"Map '{mapName}' needs a valid prefix followed by '_' and a name.", nameof(mapName));
    }
}
