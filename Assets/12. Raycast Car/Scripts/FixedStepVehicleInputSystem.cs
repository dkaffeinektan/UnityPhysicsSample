using Unity.Burst;
using Unity.Entities;
using Unity.Physics.Systems;

// Smooths the driving input of vehicles tagged with FixedStepVehicle, once per physics step
[UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
[UpdateBefore(typeof(PhysicsSystemGroup))]
[BurstCompile]
partial struct FixedStepVehicleInputSystem : ISystem
{
    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<VehicleInput>();
        state.RequireForUpdate<FixedStepVehicle>();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        var input = SystemAPI.GetSingleton<VehicleInput>();

        foreach (var (speed, steering)
                 in SystemAPI.Query<RefRW<VehicleSpeed>, RefRW<VehicleSteering>>().WithAll<ActiveVehicle, FixedStepVehicle>())
        {
            VehicleInputHandlingSystem.ApplyDrivingInput(input, ref speed.ValueRW, ref steering.ValueRW);
        }
    }
}
