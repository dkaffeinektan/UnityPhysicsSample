using Unity.Entities;
using UnityEngine;

// Vehicles with this tag have their driving input smoothed by FixedStepVehicleInputSystem, once per physics step,
// instead of by VehicleInputHandlingSystem, once per rendered frame.
struct FixedStepVehicle : IComponentData {}

// Makes the motion of a vehicle advance only on the fixed physics step, so it does not depend on the frame rate
[DisallowMultipleComponent]
[RequireComponent(typeof(VehicleAuthoring))]
class FixedStepVehicleAuthoring : MonoBehaviour
{
    // applies to the whole physics simulation, not only to this vehicle
    [Min(1)]
    public int StepsPerSecond = 60;

    class Baker : Baker<FixedStepVehicleAuthoring>
    {
        public override void Bake(FixedStepVehicleAuthoring authoring)
        {
            AddComponent<FixedStepVehicle>(GetEntity(TransformUsageFlags.Dynamic));

            // on its own entity, because FixedStepSystem destroys the entity once the time step is set
            var timestepEntity = CreateAdditionalEntity(TransformUsageFlags.None);
            AddComponent(timestepEntity, new SetFixedTimestep
            {
                Value = 1f / authoring.StepsPerSecond
            });
        }
    }
}
