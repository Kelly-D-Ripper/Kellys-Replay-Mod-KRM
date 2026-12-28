using NuclearOption.SceneLoading;
using UnityEngine;

namespace ReplayMod.Misc;

// Adapters for native APIs that changed in Nuclear Option 0.35.
internal static class NativeCompat
{
    // Native indices became one-based structs with zero meaning "none". Replay
    // files keep the zero-based byte, so existing recordings bind to the same parts.
    internal static byte ReplayId(this UnitPart part)=>unchecked((byte)part.id.Index);
    internal static byte ReplayId(this DamageableIndex id)=>unchecked((byte)id.Index);
    internal static byte ReplayId(this PilotIndex id)=>unchecked((byte)id.Index);

    // MapLoader is now a preloaded asset instead of a scene component. Its
    // accessor logs an error before the main menu has finished loading it.
    internal static MapLoader Maps=>MapLoader.loader.IsLoaded?MapLoader.i:null;
    internal static MapKey CurrentMap
    {
        get
        {
            var details=Maps?.CurrentDetails;
            if(details==null)return default;
            var key=details.JsonKey;
            // The game resolves maps by path and no longer uses the key type, but
            // the replay header still requires an explicit one.
            #pragma warning disable CS0618
            return key.Type==MapKey.KeyType.None&&!string.IsNullOrEmpty(key.Path)?MapKey.GameWorldPrefab(key.Path):key;
            #pragma warning restore CS0618
        }
    }
    internal static bool CanLoad(MapKey key)=>!string.IsNullOrEmpty(key.Path)&&Maps!=null&&Maps.TryResolveKey(key,out _);
    internal static bool IsCurrentMap(MapKey key)=>!string.IsNullOrEmpty(key.Path)&&Maps!=null&&
        Maps.TryResolveKey(key,out var details)&&details!=null&&ReferenceEquals(details,Maps.CurrentDetails);
    // Scene-owned object identifying one loaded map instance.
    internal static MapSettings LoadedMap
    {
        get
        {
            var level=NetworkSceneSingleton<LevelInfo>.i;
            return level!=null&&Maps?.CurrentDetails!=null?level.LoadedMapSettings:null;
        }
    }

    // Native wind now eases towards a target. Replays need the exact value at
    // once, so set the target and the displayed state together. The recorded
    // arc is in degrees either side; the native range is a 0-1 fraction of 180.
    internal static float WindArc(LevelInfo level)=>level.windRandomRange*180f;
    internal static void SetWindArc(LevelInfo level,float degrees)=>level.windRandomRange=Mathf.Clamp01(degrees/180f);
    internal static void SetWind(LevelInfo level,float speed,float heading)
    {
        level.SetWindSpeed(speed,0f);level.SetWindHeading(heading,0f);
        level.NetworkwindSpeed=level.windTargetSpeed;level.UpdateWindHeading(heading);
    }

    // Matches the pitch curve in Turbojet.Animate and Turbofan.Animate.
    internal static float TurbinePitch(float rpmRatio,float basePitch,float range)=>basePitch+(rpmRatio-0.3f)/0.7f*range;
}
