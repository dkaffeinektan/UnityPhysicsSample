using Demos;
using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Physics.Extensions;
using Unity.Physics.Systems;
using Unity.Transforms;

/// <summary>
/// Settings and state of the side flip, which throws a vehicle sideways and lands it upside down.
/// </summary>
struct VehicleSideFlip : IComponentData
{
    public float Distance;
    public float Height;

    public int RequestedDirection; // negative for left, positive for right, consumed by the next physics step
    public byte IsLocked; // set by a flip, cleared once every wheel touches the ground
    public byte IsFlipping;

    // the path is that of the center of the collider: the center of mass can be far outside the vehicle
    public float3 LocalPivot;
    public float3 StartPivot;
    public quaternion StartRotation;
    public float3 StartVelocity;
    public float3 RollAxis;
    public float RollAngle;
    public float Gravity;
    public float Elapsed;
    public float Duration;

    public float3 GetPivot(float time)
    {
        float3 pivot = StartPivot + StartVelocity * time;
        pivot.y -= 0.5f * Gravity * time * time;
        return pivot;
    }

    public quaternion GetRotation(float time)
    {
        return math.mul(quaternion.AxisAngle(RollAxis, RollAngle * time / Duration), StartRotation);
    }

    public float3 GetCenterOfMass(float time, float3 localCenterOfMass)
    {
        return GetPivot(time) + math.rotate(GetRotation(time), localCenterOfMass - LocalPivot);
    }
}

/// <summary>
/// Starts the requested side flips and drives the velocity of flipping vehicles along their path, once per physics step.
/// </summary>
[UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
[UpdateBefore(typeof(PhysicsSystemGroup))]
[BurstCompile]
partial struct VehicleSideFlipSystem : ISystem
{
    // a vehicle this far from its path has hit something, so the simulation takes over
    const float MAX_PATH_DEVIATION = 0.25f;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<VehicleSideFlip>();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        UnlockGroundedVehicles(ref state);

        float deltaTime = SystemAPI.Time.DeltaTime;
        float worldGravity = SystemAPI.TryGetSingleton(out PhysicsStep physicsStep)
            ? -physicsStep.Gravity.y
            : -PhysicsStep.Default.Gravity.y;

        foreach ((RefRW<VehicleSideFlip> sideFlip, RefRW<PhysicsVelocity> velocity, RefRO<PhysicsMass> mass,
                  RefRO<PhysicsCollider> collider, RefRO<LocalTransform> transform, Entity entity)
                 in SystemAPI.Query<RefRW<VehicleSideFlip>, RefRW<PhysicsVelocity>, RefRO<PhysicsMass>,
                     RefRO<PhysicsCollider>, RefRO<LocalTransform>>().WithEntityAccess())
        {
            int direction = sideFlip.ValueRO.RequestedDirection;
            sideFlip.ValueRW.RequestedDirection = 0;

            float gravity = SystemAPI.HasComponent<PhysicsGravityFactor>(entity)
                ? worldGravity * SystemAPI.GetComponent<PhysicsGravityFactor>(entity).Value
                : worldGravity;

            // there is no arc to follow without gravity
            if (direction != 0 && sideFlip.ValueRO.IsLocked == 0 && gravity > 0f)
            {
                Aabb bounds = collider.ValueRO.Value.Value.CalculateAabb();
                float clearance = GetGroundClearance(ref state, entity, bounds, transform.ValueRO);
                StartFlip(ref sideFlip.ValueRW, math.sign(direction), gravity, bounds.Center, clearance, transform.ValueRO, velocity.ValueRO);
            }

            if (sideFlip.ValueRO.IsFlipping != 0)
                UpdateFlip(ref sideFlip.ValueRW, ref velocity.ValueRW, mass.ValueRO, transform.ValueRO, deltaTime);
        }
    }

    void UnlockGroundedVehicles(ref SystemState state)
    {
        foreach ((RefRW<VehicleSideFlip> sideFlip, Entity entity)
                 in SystemAPI.Query<RefRW<VehicleSideFlip>>().WithAll<VehicleConfiguration>().WithEntityAccess())
        {
            if (sideFlip.ValueRO.IsLocked == 0 || sideFlip.ValueRO.IsFlipping != 0)
                continue;

            bool isGrounded = true;
            foreach (RefRO<Wheel> wheel in SystemAPI.Query<RefRO<Wheel>>())
                isGrounded &= wheel.ValueRO.Vehicle != entity || wheel.ValueRO.IsTouchingGround != 0;

            if (isGrounded)
                sideFlip.ValueRW.IsLocked = 0;
        }
    }

    // height of the underside above the ground, or 0 when no wheel touches the ground
    float GetGroundClearance(ref SystemState state, Entity vehicle, in Aabb bounds, in LocalTransform transform)
    {
        float groundHeight = 0f;
        int touchingCount = 0;
        foreach (RefRO<Wheel> wheel in SystemAPI.Query<RefRO<Wheel>>())
        {
            if (wheel.ValueRO.Vehicle == vehicle && wheel.ValueRO.IsTouchingGround != 0)
            {
                groundHeight += wheel.ValueRO.GroundHeight;
                touchingCount++;
            }
        }

        if (touchingCount == 0)
            return 0f;

        float underside = transform.TransformPoint(bounds.Center).y - 0.5f * bounds.Extents.y;
        return math.max(0f, underside - groundHeight / touchingCount);
    }

    static void StartFlip(ref VehicleSideFlip sideFlip, float direction, float gravity, float3 localPivot,
        float groundClearance, in LocalTransform transform, in PhysicsVelocity velocity)
    {
        float3 forward = math.forward(transform.Rotation);
        float3 up = math.mul(transform.Rotation, math.up());

        // a vehicle standing on its nose has no horizontal forward, but then its up is horizontal
        float3 flatUp = math.normalizesafe(new float3(up.x, 0f, up.z), math.forward());
        float3 flatForward = math.normalizesafe(new float3(forward.x, 0f, forward.z), flatUp);
        float3 side = math.cross(math.up(), flatForward) * direction;

        float launchSpeed = math.sqrt(2f * gravity * sideFlip.Height);
        // upside down, the vehicle has no wheels under it and reaches the ground below its starting height
        float duration = (launchSpeed + math.sqrt(2f * gravity * (sideFlip.Height + groundClearance))) / gravity;

        sideFlip.IsLocked = 1;
        sideFlip.IsFlipping = 1;
        sideFlip.LocalPivot = localPivot;
        sideFlip.StartPivot = transform.TransformPoint(localPivot);
        sideFlip.StartRotation = transform.Rotation;
        sideFlip.StartVelocity = flatForward * math.dot(velocity.Linear, flatForward)
            + side * (sideFlip.Distance / duration)
            + math.up() * launchSpeed;
        sideFlip.RollAxis = math.cross(math.up(), side);
        // roll up to upside down, whatever the roll of the vehicle when the flip starts
        sideFlip.RollAngle = math.PI - math.atan2(math.dot(up, side), up.y);
        sideFlip.Gravity = gravity;
        sideFlip.Elapsed = 0f;
        sideFlip.Duration = duration;
    }

    static void UpdateFlip(ref VehicleSideFlip sideFlip, ref PhysicsVelocity velocity, in PhysicsMass mass,
        in LocalTransform transform, float deltaTime)
    {
        float time = sideFlip.Elapsed;

        float3 pivot = transform.TransformPoint(sideFlip.LocalPivot);
        if (math.distance(pivot, sideFlip.GetPivot(time)) > MAX_PATH_DEVIATION)
        {
            sideFlip.IsFlipping = 0;
            return;
        }

        if (time >= sideFlip.Duration)
        {
            sideFlip.IsFlipping = 0;
            velocity.Linear = sideFlip.StartVelocity - math.up() * (sideFlip.Gravity * time);
            velocity.Angular = float3.zero;
            return;
        }

        // the last step ends exactly on the end of the path
        float nextTime = sideFlip.Duration - time < 1.5f * deltaTime ? sideFlip.Duration : time + deltaTime;
        float3 centerOfMass = sideFlip.GetCenterOfMass(time, mass.CenterOfMass);
        float3 nextCenterOfMass = sideFlip.GetCenterOfMass(nextTime, mass.CenterOfMass);

        velocity.Linear = (nextCenterOfMass - centerOfMass) / deltaTime;
        // the physics step adds gravity to this velocity, but the path already includes it
        velocity.Linear.y += sideFlip.Gravity * deltaTime;

        float rollSpeed = sideFlip.RollAngle * (nextTime - time) / (sideFlip.Duration * deltaTime);
        velocity.SetAngularVelocityWorldSpace(mass, transform.Rotation, sideFlip.RollAxis * rollSpeed);

        sideFlip.Elapsed = nextTime;
    }
}
