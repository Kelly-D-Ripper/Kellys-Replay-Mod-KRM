using System;
using System.Collections.Generic;
using ReplayMod.Events;
using ReplayMod.Events.ConcreteEvents;
using UnityEngine;

namespace ReplayMod.Core;

// Turrets and slower units are mostly motionless, and repeating their unchanged
// state made up about two thirds of a large recording. Aircraft and missiles
// have their own capture and are still sampled at a fixed rate.
public partial class Recorder
{
    private sealed class SteadyTurret
    {
        internal Turret Turret;internal ReplaySampleGate Gate;
        internal bool HasSample;internal byte Station;internal float Elevation,Traverse;
    }
    private sealed class SteadyPose
    {
        internal Unit Unit;internal ReplaySampleGate Gate;
        internal bool HasSample;internal GlobalPosition Position;internal Quaternion Rotation;internal Vector3 Velocity;
    }
    private readonly Dictionary<PersistentID,SteadyPose> _steadyPoses=new Dictionary<PersistentID,SteadyPose>();

    private void RecordTurret(uint unitId,SteadyTurret state)
    {
        var turret=state.Turret;
        // Reading two angles is cheap, so a held turret is checked every frame.
        if(!state.Gate.Due(_virtualTime,ReplayManager.TurretsUpdateInterval,0)||turret==null||turret.currentWeaponStation==null)return;
        byte station=turret.currentWeaponStation.Number;float elevation=turret.elevationAngle,traverse=turret.traverseAngle;
        var action=state.Gate.Next(_virtualTime,state.HasSample&&station==state.Station&&elevation==state.Elevation&&traverse==state.Traverse);
        if(action==ReplaySampleAction.Skip)return;
        var sample=ReplayEventFactory.GetEvent<UpdateTurretEvent>();
        sample.Time=_virtualTime;sample.attachedUnitId=unitId;sample.turretIdx=turret.turretIndex;
        if(action==ReplaySampleAction.WriteCurrent)
        {
            sample.weaponStationIdx=station;sample.elevationAngle=elevation;sample.traverseAngle=traverse;
            // An invalid sample is reported and dropped by QueueEvent.
            if(sample.HasFiniteAngles()){state.HasSample=true;state.Station=station;state.Elevation=elevation;state.Traverse=traverse;}
        }
        else{sample.weaponStationIdx=state.Station;sample.elevationAngle=state.Elevation;sample.traverseAngle=state.Traverse;}
        QueueEvent(sample);
    }

    private void RecordSteadyPose(PersistentID id,Unit unit,double registeredTime,double interval)
    {
        // Recorded IDs can be reused by another unit.
        if(!_steadyPoses.TryGetValue(id,out var state)||!ReferenceEquals(state.Unit,unit))
            _steadyPoses[id]=state=new SteadyPose{Unit=unit,Gate=new ReplaySampleGate(registeredTime)};
        if(!state.Gate.Due(_virtualTime,interval,interval/4))return;
        var position=unit.transform.position.ToGlobalPosition();var rotation=unit.transform.rotation;
        var velocity=unit.rb!=null?unit.rb.velocity:Vector3.zero;
        var action=state.Gate.Next(_virtualTime,state.HasSample&&Same(state,position,rotation,velocity));
        if(action==ReplaySampleAction.Skip)return;
        if(action==ReplaySampleAction.WriteCurrent)
        {
            if(ReplayPoseValidation.Finite(position,rotation,velocity))
            {state.HasSample=true;state.Position=position;state.Rotation=rotation;state.Velocity=velocity;}
        }
        else{position=state.Position;rotation=state.Rotation;velocity=state.Velocity;}
        var sample=ReplayEventFactory.GetEvent<UpdatePositionEvent>();
        sample.Time=_virtualTime;sample.unitId=id.Id;sample.position=position;sample.rotation=rotation;sample.velocity=velocity;
        QueueEvent(sample);
    }
    // Exact comparison: Unity's own operators treat nearly equal values as equal.
    private static bool Same(SteadyPose a,GlobalPosition p,Quaternion q,Vector3 v)=>
        a.Position.x==p.x&&a.Position.y==p.y&&a.Position.z==p.z&&
        a.Rotation.x==q.x&&a.Rotation.y==q.y&&a.Rotation.z==q.z&&a.Rotation.w==q.w&&
        a.Velocity.x==v.x&&a.Velocity.y==v.y&&a.Velocity.z==v.z;
}
