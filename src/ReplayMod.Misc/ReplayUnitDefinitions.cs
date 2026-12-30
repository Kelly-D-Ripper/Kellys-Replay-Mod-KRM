using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NuclearOption.SceneLoading;
using UnityEngine;

namespace ReplayMod.Misc;

// Some 0.35 maps place buildings and scenery whose definitions are not in the
// global Encyclopedia. They only exist while their map is loaded.
internal static class ReplayUnitDefinitions
{
    private static readonly Dictionary<string,UnitDefinition> mapOnly=new Dictionary<string,UnitDefinition>(StringComparer.Ordinal);

    internal static bool TryGet(string key,out UnitDefinition definition)=>
        Encyclopedia.Lookup.TryGetValue(key,out definition)||mapOnly.TryGetValue(key,out definition)&&definition!=null;

    // Call with the recorded map loaded, before its own units are cleared. The
    // references keep the definitions and prefabs loaded during playback.
    internal static void CaptureLoadedMap()
    {
        mapOnly.Clear();
        foreach(var definition in Resources.FindObjectsOfTypeAll<UnitDefinition>())
            if(definition!=null&&definition.unitPrefab!=null&&!string.IsNullOrEmpty(definition.jsonKey)&&
                !Encyclopedia.Lookup.ContainsKey(definition.jsonKey)&&!mapOnly.ContainsKey(definition.jsonKey))
                mapOnly.Add(definition.jsonKey,definition);
    }
    internal static void Clear()=>mapOnly.Clear();

    // Before the recorded map is loaded, an unknown key may still belong to it.
    // It can only be rejected early when that map is already the current one.
    internal static void RequireBeforeLoad(IEnumerable<string> keys,MapKey map)
    {
        var missing=keys.Where(key=>!Encyclopedia.Lookup.ContainsKey(key)).ToArray();
        if(missing.Length==0)return;
        if(NativeCompat.LoadedMap!=null&&NativeCompat.IsCurrentMap(map))
        {
            var loaded=new HashSet<string>(Resources.FindObjectsOfTypeAll<UnitDefinition>().Where(d=>d!=null&&d.unitPrefab!=null).Select(d=>d.jsonKey),StringComparer.Ordinal);
            Require(missing,loaded.Contains);
        }
        else Plugin.SafeLog("Replay uses "+missing.Length+" unit definitions outside the Encyclopedia; checking them after the map loads");
    }
    internal static void RequireLoaded(IEnumerable<string> keys)=>Require(keys,key=>TryGet(key,out _));

    private static void Require(IEnumerable<string> keys,Func<string,bool> available)
    {
        var missing=keys.Where(key=>!available(key)).OrderBy(key=>key,StringComparer.Ordinal).ToArray();
        if(missing.Length>0)throw new InvalidDataException("Replay requires missing unit definitions: "+string.Join(", ",missing.Take(20))+(missing.Length>20?" (and "+(missing.Length-20)+" more)":""));
    }
}
