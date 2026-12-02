using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using ReplayMod.Core;
using UnityEngine;
using UnityEngine.LowLevel;

// Plays a supplied recording and attributes frame time to Unity player-loop
// phases and to the replay mod's own per-frame methods and Harmony patches.
public static class PerfProfileProbe
{
    sealed class Counter { public long ticks, calls; }
    static readonly Dictionary<MethodBase, Counter> methods = new Dictionary<MethodBase, Counter>();
    static readonly List<string> phaseNames = new List<string>();
    static long[] phaseTicks = new long[0], phaseCalls = new long[0];
    static int current = -1; static long currentStart;
    static bool on;
    static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    public static void TimePrefix(out long __state) { __state = on ? Stopwatch.GetTimestamp() : 0; }
    public static void TimePostfix(long __state, MethodBase __originalMethod)
    {
        if (__state == 0) return;
        if (!methods.TryGetValue(__originalMethod, out var c)) methods[__originalMethod] = c = new Counter();
        c.ticks += Stopwatch.GetTimestamp() - __state; c.calls++;
    }

    static void Mark(int label)
    {
        long now = Stopwatch.GetTimestamp();
        if (on && current >= 0) { phaseTicks[current] += now - currentStart; phaseCalls[current]++; }
        current = label; currentStart = now;
    }
    static PlayerLoopSystem Marker(int label) => new PlayerLoopSystem { type = typeof(PerfProfileProbe), updateDelegate = () => Mark(label) };
    static PlayerLoopSystem Instrument(PlayerLoopSystem root)
    {
        var top = root.subSystemList.ToArray();
        for (int t = 0; t < top.Length; t++)
        {
            var children = top[t].subSystemList; if (children == null || children.Length == 0) continue;
            var wrapped = new List<PlayerLoopSystem>();
            foreach (var child in children)
            {
                int label = phaseNames.Count; phaseNames.Add(top[t].type?.Name + "." + child.type?.Name);
                wrapped.Add(Marker(label)); wrapped.Add(child);
            }
            wrapped.Add(Marker(-1)); top[t].subSystemList = wrapped.ToArray();
        }
        root.subSystemList = top; phaseTicks = new long[phaseNames.Count]; phaseCalls = new long[phaseNames.Count];
        return root;
    }

    static int PatchModMethods(Harmony harmony, Action<string> log)
    {
        var mod = typeof(ReplayManager).Assembly;
        var targets = new HashSet<MethodBase>();
        var name = new Regex(@"^(Update|LateUpdate|FixedUpdate|OnGUI|MoveUnit|MoveTurrets|Flush\w*|Refresh\w*|UpdateInputs|ConfigureReplayPhysics|SmoothMotion|Update\w+|TryCommitFrame|DrainAvailable|ExecuteReplayEvent|Tick|Pump|DrainActions|SampleFrame|MoveCamera)$");
        foreach (var type in AccessTools.GetTypesFromAssembly(mod))
        {
            if (type.ContainsGenericParameters || type.Namespace == null || type.Namespace.StartsWith("ReplayMod.Events")) continue;
            foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (name.IsMatch(m.Name) && !m.IsAbstract && !m.ContainsGenericParameters && m.GetMethodBody() != null) targets.Add(m);
        }
        // The mod's own Harmony prefixes/postfixes run inside native per-frame code.
        foreach (var original in Harmony.GetAllPatchedMethods().ToList())
        {
            var info = Harmony.GetPatchInfo(original); if (info == null) continue;
            foreach (var p in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
                if (p.owner == "ReplayMod" || p.owner.StartsWith("com.chiester3105")) targets.Add(p.PatchMethod);
        }
        var prefix = new HarmonyMethod(typeof(PerfProfileProbe).GetMethod(nameof(TimePrefix)));
        var postfix = new HarmonyMethod(typeof(PerfProfileProbe).GetMethod(nameof(TimePostfix)));
        int ok = 0, failed = 0;
        foreach (var m in targets) { try { harmony.Patch(m, prefix, postfix); ok++; } catch { failed++; } }
        log("PERF instrumented methods=" + ok + " failed=" + failed);
        return ok;
    }

    static string Label(MethodBase m)
    {
        var t = m.DeclaringType; string owner = t?.DeclaringType != null ? t.DeclaringType.Name + "+" + t.Name : t?.Name;
        return owner + "." + m.Name + (m.GetParameters().Length > 0 && m.Name == "MoveUnit" ? "(" + m.GetParameters().Length + ")" : "");
    }

    static string SceneStats()
    {
        var units = UnityEngine.Object.FindObjectsOfType<Unit>();
        var kinds = units.GroupBy(u => u is Aircraft ? "Aircraft" : u is Missile ? "Missile" : u is Building ? "Building" : u is GroundVehicle ? "Vehicle" : u is Ship ? "Ship" : "Other")
            .Select(g => g.Key + "=" + g.Count());
        var aircraft = units.OfType<Aircraft>().ToArray();
        var bodies = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
        int dynamicBodies = bodies.Count(b => !b.isKinematic), awake = bodies.Count(b => !b.isKinematic && !b.IsSleeping());
        int colliders = UnityEngine.Object.FindObjectsOfType<Collider>().Length;
        int particles = UnityEngine.Object.FindObjectsOfType<ParticleSystem>().Count(p => p.IsAlive());
        int audio = UnityEngine.Object.FindObjectsOfType<AudioSource>().Count(a => a.isPlaying);
        int lights = UnityEngine.Object.FindObjectsOfType<Light>().Count(l => l.enabled);
        int behaviours = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>().Count(b => b.isActiveAndEnabled);
        return "units=" + units.Length + " [" + string.Join(",", kinds) + "] aircraftSimplePhysics=" + aircraft.Count(a => a.simplePhysics) + "/" + aircraft.Length +
            " rigidbodies=" + bodies.Length + " dynamic=" + dynamicBodies + " awake=" + awake + " colliders=" + colliders +
            " liveParticleSystems=" + particles + " playingAudio=" + audio + " lights=" + lights + " activeBehaviours=" + behaviours +
            " fixedDt=" + Time.fixedDeltaTime + " maxDt=" + Time.maximumDeltaTime;
    }

    static async UniTask Measure(string label, float seconds, Action<string> log)
    {
        foreach (var c in methods.Values) { c.ticks = 0; c.calls = 0; }
        var w0 = typeof(ReplayManager).Assembly.GetType("ReplayMod.Core.ReplayPoseWriter");
        if (w0 != null) foreach (var f in new[] { "Written", "Skipped", "BodyOnly" }) AccessTools.Field(w0, f).SetValue(null, 0);
        Array.Clear(phaseTicks, 0, phaseTicks.Length); Array.Clear(phaseCalls, 0, phaseCalls.Length);
        var frames = new List<float>(); long started = Stopwatch.GetTimestamp(); on = true;
        float end = Time.realtimeSinceStartup + seconds;
        var tracked = UnityEngine.Object.FindObjectsOfType<Unit>();
        var last = tracked.Select(u => u != null ? u.transform.position : Vector3.zero).ToArray();
        var moved = new Dictionary<string, long>();
        while (Time.realtimeSinceStartup < end)
        {
            await UniTask.NextFrame(PlayerLoopTiming.LastPostLateUpdate); frames.Add(Time.unscaledDeltaTime * 1000f);
            for (int i = 0; i < tracked.Length; i++)
            {
                if (tracked[i] == null) continue; var p = tracked[i].transform.position;
                if ((p - last[i]).sqrMagnitude > 1e-8f) { string k = tracked[i].GetType().Name; moved.TryGetValue(k, out long c); moved[k] = c + 1; }
                last[i] = p;
            }
        }
        on = false; double wall = Ms(Stopwatch.GetTimestamp() - started); int n = Math.Max(1, frames.Count);
        frames.Sort(); float p95 = frames[Math.Min(frames.Count - 1, (int)(frames.Count * .95))];
        int fixedIndex = phaseNames.FindIndex(p => p.EndsWith("ScriptRunBehaviourFixedUpdate"));
        double fixedSteps = fixedIndex >= 0 ? phaseCalls[fixedIndex] / (double)n : 0;
        log("PERF " + label + " frames=" + frames.Count + " fps=" + (frames.Count / (wall / 1000)).ToString("F1") + " avgMs=" + (wall / n).ToString("F2") + " p95Ms=" + p95.ToString("F2") + " fixedStepsPerFrame=" + fixedSteps.ToString("F2") + " " + SceneStats());
        var phases = Enumerable.Range(0, phaseNames.Count).Where(i => phaseTicks[i] > 0).OrderByDescending(i => phaseTicks[i]).Take(14)
            .Select(i => phaseNames[i] + "=" + (Ms(phaseTicks[i]) / n).ToString("F2"));
        var writer = typeof(ReplayManager).Assembly.GetType("ReplayMod.Core.ReplayPoseWriter");
        if (writer != null)
        {
            string Take(string field) { var f = AccessTools.Field(writer, field); int v = (int)f.GetValue(null); f.SetValue(null, 0); return field + "=" + (v / (double)n).ToString("F1"); }
            log("PERF " + label + " pose writes per frame: " + Take("Written") + " " + Take("Skipped") + " " + Take("BodyOnly"));
        }
        log("PERF " + label + " units moving per frame: " + string.Join(" ", moved.OrderByDescending(p => p.Value).Select(p => p.Key + "=" + (p.Value / (double)Math.Max(1, frames.Count)).ToString("F1"))));
        log("PERF " + label + " phases ms/frame: " + string.Join(" ", phases));
        double modTotal = 0;
        var top = methods.Where(p => p.Value.calls > 0).OrderByDescending(p => p.Value.ticks).Take(28).ToList();
        foreach (var p in methods) modTotal += Ms(p.Value.ticks);
        log("PERF " + label + " mod methods ms/frame (nested, inclusive): " + string.Join(" ", top.Select(p => Label(p.Key) + "=" + (Ms(p.Value.ticks) / n).ToString("F3") + "x" + (p.Value.calls / (double)n).ToString("F0"))));
    }

    public static async UniTask Run(string fileName, Action<string> log)
    {
        var harmony = new Harmony("local.ghost.perf");
        if (Environment.GetEnvironmentVariable("REPLAY_PERF_NOHOOKS") != "1") PatchModMethods(harmony, log);
        var original = PlayerLoop.GetCurrentPlayerLoop();
        PlayerLoop.SetPlayerLoop(Instrument(PlayerLoop.GetCurrentPlayerLoop()));
        try
        {
            if (Environment.GetEnvironmentVariable("REPLAY_PERF_UNCAPPED") == "1") { GameManager.OverrideTargetFrameRate = 1000; Application.targetFrameRate = 1000; QualitySettings.vSyncCount = 0; }
            log("PERF physics simulationMode=" + Physics.simulationMode + " autoSyncTransforms=" + Physics.autoSyncTransforms + " solverIterations=" + Physics.defaultSolverIterations);
            log("PERF device=" + SystemInfo.graphicsDeviceName + " cpu=" + SystemInfo.processorType + " resolution=" + Screen.width + "x" + Screen.height + " vsync=" + QualitySettings.vSyncCount + " targetFPS=" + Application.targetFrameRate);
            await ReplayManager.i.SwitchState(ModStates.Idle);
            await ReplayManager.i.StartPlaying(fileName);
            float until = Time.realtimeSinceStartup + 240;
            while (!(ReplayRuntime.IsPlayback && ReplayManager.i.Playback != null && !ReplayManager.i.Playback.IsSeeking)) { if (Time.realtimeSinceStartup > until) throw new TimeoutException("replay open"); await UniTask.NextFrame(); }
            var player = ReplayManager.i.Playback; player.Pause();
            log("PERF replay duration=" + player.replayDuration.ToString("F1"));
            string points = Environment.GetEnvironmentVariable("REPLAY_PERF_POINTS") ?? ".2,.45,.7";
            foreach (var fraction in points.Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)))
            {
                double at = player.replayDuration * fraction;
                await player.TimelineJump(at, 0, false); player.Pause();
                float settle = Time.realtimeSinceStartup + 3; while (Time.realtimeSinceStartup < settle) await UniTask.NextFrame();
                string at1 = "t=" + at.ToString("F0");
                await Measure(at1 + " paused", 4, log);
                player.SetPlaybackSpeed(1f); player.Resume();
                await Measure(at1 + " play1x", 8, log);
                player.SetPlaybackSpeed(.25f);
                await Measure(at1 + " play0.25x", 6, log);
                player.Pause(); player.SetPlaybackSpeed(1f);
            }
            if (Environment.GetEnvironmentVariable("REPLAY_PERF_ATTRIBUTE") == "1")
            {
                double at = player.replayDuration * .2; await player.TimelineJump(at, 0, false); player.Pause();
                float settle = Time.realtimeSinceStartup + 3; while (Time.realtimeSinceStartup < settle) await UniTask.NextFrame();
                player.SetPlaybackSpeed(1f); player.Resume();
                await Measure("attr baseline", 8, log);
                var kinematic = UnityEngine.Object.FindObjectsOfType<Unit>().Where(u => u is GroundVehicle || u is Ship).SelectMany(u => u.GetComponentsInChildren<Rigidbody>()).Where(b => !b.isKinematic).ToList();
                foreach (var b in kinematic) b.isKinematic = true;
                await Measure("attr vehicles+ships kinematic", 8, log);
                foreach (var b in kinematic) if (b != null) b.isKinematic = false;
                var mode = Physics.simulationMode; Physics.simulationMode = SimulationMode.Script;
                await Measure("attr physics simulation off", 8, log);
                Physics.simulationMode = mode;
                foreach (var b in kinematic) if (b != null) b.isKinematic = false;
                await Measure("attr restored", 8, log);
                foreach (var v in UnityEngine.Object.FindObjectsOfType<GroundVehicle>()) v.gameObject.SetActive(false);
                await Measure("attr vehicles disabled", 8, log);
                foreach (var v in UnityEngine.Object.FindObjectsOfType<Ship>()) v.gameObject.SetActive(false);
                await Measure("attr vehicles+ships disabled", 8, log);
                foreach (var v in UnityEngine.Object.FindObjectsOfType<Aircraft>()) v.gameObject.SetActive(false);
                await Measure("attr vehicles+ships+aircraft disabled", 8, log);
            }
            if (Environment.GetEnvironmentVariable("REPLAY_PERF_COLLIDERS") == "1")
            {
                double at = player.replayDuration * .45; await player.TimelineJump(at, 0, false); player.Pause();
                float settle = Time.realtimeSinceStartup + 3; while (Time.realtimeSinceStartup < settle) await UniTask.NextFrame();
                player.SetPlaybackSpeed(1f); player.Resume();
                List<Collider> Colliders(Func<Unit, bool> pick) => UnityEngine.Object.FindObjectsOfType<Unit>().Where(pick).SelectMany(u => u.GetComponentsInChildren<Collider>()).Where(c => c.enabled).ToList();
                await Measure("coll baseline", 8, log);
                var air = Colliders(u => u is Aircraft); log("PERF aircraft colliders=" + air.Count);
                foreach (var c in air) c.enabled = false;
                await Measure("coll aircraft colliders off", 8, log);
                foreach (var c in air) if (c != null) c.enabled = true;
                await Measure("coll restored", 8, log);
                var airBodies = UnityEngine.Object.FindObjectsOfType<Aircraft>().SelectMany(a => a.GetComponentsInChildren<Rigidbody>()).ToList();
                log("PERF aircraft bodies=" + airBodies.Count + " dynamic=" + airBodies.Count(b => !b.isKinematic) + " autoCOM=" + airBodies.Count(b => b.automaticCenterOfMass) + " autoInertia=" + airBodies.Count(b => b.automaticInertiaTensor) + " interpolation=" + string.Join(",", airBodies.Select(b => b.interpolation.ToString()).Distinct()));
                foreach (var b in airBodies) { b.automaticCenterOfMass = false; b.automaticInertiaTensor = false; }
                await Measure("coll aircraft fixed mass properties", 8, log);
                foreach (var b in airBodies) { b.automaticCenterOfMass = true; b.automaticInertiaTensor = true; }
                var airDynamic = airBodies.Where(b => !b.isKinematic).ToList(); foreach (var b in airDynamic) b.isKinematic = true;
                await Measure("coll aircraft kinematic", 8, log);
                foreach (var b in airDynamic) if (b != null) b.isKinematic = false;
                await Measure("coll restored again", 8, log);
                var ground = Colliders(u => u is GroundVehicle || u is Ship); log("PERF vehicle+ship colliders=" + ground.Count);
                foreach (var c in ground) c.enabled = false;
                await Measure("coll vehicle+ship colliders off", 8, log);
                foreach (var c in air) if (c != null) c.enabled = false;
                await Measure("coll all unit colliders off", 8, log);
                foreach (var c in air.Concat(ground)) if (c != null) c.enabled = true;
            }
            log("PERF PASS profile completed");
        }
        finally { on = false; PlayerLoop.SetPlayerLoop(original); harmony.UnpatchSelf(); }
    }
}
