using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

struct VehicleInput : IComponentData
{
    public float2 Looking;
    public float2 Steering;
    public float Throttle;
    public int Change; // positive to change to a subsequent vehicle, negative to change to a previous one
    public int JointChange;
    public int SideFlip; // negative to flip to the left, positive to flip to the right
}

[RequireMatchingQueriesForUpdate]
[UpdateInGroup(typeof(InitializationSystemGroup))]
partial struct VehicleInputHandlingSystem : ISystem
{
    // the damping is applied per call, so the response depends on how often this is called
    internal static void ApplyDrivingInput(in VehicleInput input, ref VehicleSpeed speed, ref VehicleSteering steering)
    {
        var newSpeed = input.Throttle * speed.TopSpeed;
        speed.DriveEngaged = (byte)(newSpeed == 0f ? 0 : 1);
        speed.DesiredSpeed = math.lerp(speed.DesiredSpeed, newSpeed, speed.Damping);

        var newSteeringAngle = input.Steering.x * steering.MaxSteeringAngle;
        steering.DesiredSteeringAngle = math.lerp(steering.DesiredSteeringAngle, newSteeringAngle, steering.Damping);
    }

    public void OnUpdate(ref SystemState state)
    {
        var input = SystemAPI.GetSingleton<VehicleInput>();

        // kept on the vehicle until the next physics step, which may not run in this frame
        if (input.SideFlip != 0)
        {
            foreach (RefRW<VehicleSideFlip> sideFlip in SystemAPI.Query<RefRW<VehicleSideFlip>>().WithAll<ActiveVehicle>())
                sideFlip.ValueRW.RequestedDirection = input.SideFlip;
        }

        foreach (var (speed, steering, cameraSettings, references, entity)
                 in SystemAPI.Query<RefRW<VehicleSpeed>, RefRW<VehicleSteering>, RefRO<VehicleCameraSettings>, RefRO<VehicleCameraReferences>>().WithAll<ActiveVehicle>().WithEntityAccess())
        {
            float z = input.Looking.x;

            // FixedStepVehicleInputSystem does this once per physics step for these vehicles
            if (!SystemAPI.HasComponent<FixedStepVehicle>(entity))
                ApplyDrivingInput(input, ref speed.ValueRW, ref steering.ValueRW);

            if (SystemAPI.HasComponent<LocalTransform>(references.ValueRO.CameraOrbit))
            {
                var localTransform = SystemAPI.GetComponent<LocalTransform>(references.ValueRO.CameraOrbit);
                switch (cameraSettings.ValueRO.OrientationType)
                {
                    case VehicleCameraOrientation.Relative:
                        localTransform.Rotation = math.mul(localTransform.Rotation, quaternion.Euler(0f, z * SystemAPI.Time.DeltaTime * cameraSettings.ValueRO.OrbitAngularSpeed, 0f));
                        break;
                    case VehicleCameraOrientation.Absolute:
                        float4x4 worldFromLocal = SystemAPI.HasComponent<LocalToWorld>(references.ValueRO.CameraOrbit)
                            ? SystemAPI.GetComponent<LocalToWorld>(references.ValueRO.CameraOrbit).Value
                            : float4x4.identity;
                        float4x4 worldFromParent = SystemAPI.HasComponent<Parent>(references.ValueRO.CameraOrbit)
                            ? math.mul(worldFromLocal, math.inverse(localTransform.ToMatrix()))
                            : worldFromLocal;
                        var worldOrientation = quaternion.Euler(0f, z * math.PI, 0f);
                        localTransform.Rotation = math.mul(new quaternion(math.orthonormalize(new float3x3(worldFromParent))), worldOrientation);
                        break;
                }
                SystemAPI.SetComponent(references.ValueRO.CameraOrbit, localTransform);
            }

        }
    }
}
