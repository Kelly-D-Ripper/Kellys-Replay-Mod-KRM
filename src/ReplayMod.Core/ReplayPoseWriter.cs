using UnityEngine;

namespace ReplayMod.Core;

// Writing a transform or Rigidbody pose dirties it even when the value is
// unchanged, so the physics engine re-syncs every collider below it and keeps
// the body awake. Parked vehicles and map buildings make up most actors in a
// busy recording, and playback poses every actor twice per frame. Only write
// poses that actually differ from what the scene already holds.
internal static class ReplayPoseWriter
{
    // 0.1 mm and ~0.0002 degrees: far below anything visible, but above the
    // rounding Unity applies when it stores and normalizes a pose.
    private const float PositionTolerance = 1e-4f;
    private const float RotationTolerance = 1e-6f;

    internal static bool Near(Vector3 a, Vector3 b) =>
        Mathf.Abs(a.x - b.x) <= PositionTolerance && Mathf.Abs(a.y - b.y) <= PositionTolerance && Mathf.Abs(a.z - b.z) <= PositionTolerance;

    internal static bool Near(Quaternion a, Quaternion b) =>
        Mathf.Abs(a.x - b.x) <= RotationTolerance && Mathf.Abs(a.y - b.y) <= RotationTolerance &&
        Mathf.Abs(a.z - b.z) <= RotationTolerance && Mathf.Abs(a.w - b.w) <= RotationTolerance;

    // Returns true when the pose was written.
    internal static int Written, Skipped, BodyOnly;
    internal static bool Write(Transform transform, Rigidbody body, Vector3 position, Quaternion rotation)
    {
        bool transformSame = Near(transform.position, position) && Near(transform.rotation, rotation);
        if (transformSame && (body == null || (Near(body.position, position) && Near(body.rotation, rotation))))
        { Skipped++; return false; }
        Written++; if (transformSame) BodyOnly++;
        transform.SetPositionAndRotation(position, rotation);
        if (body != null) { body.position = position; body.rotation = rotation; }
        return true;
    }

    internal static void WriteLocal(Transform transform, Quaternion rotation)
    {
        if (!Near(transform.localRotation, rotation)) transform.localRotation = rotation;
    }

    // Setting a velocity wakes the body, so leave matching values alone.
    internal static void Velocities(Rigidbody body, Vector3 velocity)
    {
        if (body == null) return;
        var spin = body.angularVelocity;
        if (spin.x != 0 || spin.y != 0 || spin.z != 0) body.angularVelocity = Vector3.zero;
        if (!body.isKinematic && body.velocity != velocity) body.velocity = velocity;
    }
}
