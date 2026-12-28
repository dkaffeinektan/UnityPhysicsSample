namespace Eden.Floor
{
	using Unity.Burst;
	using Unity.Collections;
	using Unity.Entities;
	using Unity.Mathematics;
	using Unity.Physics;
	using Unity.Physics.Systems;
	using Unity.Transforms;

	/// <summary>
	/// Breaks the joint of the posts that a vehicle is about to hit fast enough, relative to its top speed.
	/// </summary>
	/// <remarks>
	/// It is done before the step of the impact rather than from its impulse: the vehicle would be stopped by the joint for
	/// that step, and the speed limit would depend on the masses and on the point of impact.
	/// </remarks>
	[UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
	[UpdateAfter(typeof(FloorPropSpawnSystem))]
	[UpdateBefore(typeof(PhysicsSystemGroup))]
	[BurstCompile]
	internal partial struct FloorPostBreakSystem : ISystem
	{
		#region Fields
		// The post is searched a bit further than the movement of the step, as the vehicle also turns and accelerates.
		private const float TRAVEL_MARGIN = 1.25f;
		#endregion Fields

		#region Methods
		#region System Virtuals
		[BurstCompile]
		public void OnCreate(ref SystemState state)
		{
			state.RequireForUpdate<BreakablePost>();
			state.RequireForUpdate<Vehicle>();
		}

		[BurstCompile]
		public void OnUpdate(ref SystemState state)
		{
			NativeList<Entity> brokenPosts = new NativeList<Entity>(Allocator.Temp);
			float travelTime = SystemAPI.Time.DeltaTime * TRAVEL_MARGIN;

			foreach ((RefRO<VehicleSpeed> speed, RefRO<PhysicsCollider> collider, RefRO<PhysicsVelocity> velocity, RefRO<LocalTransform> transform)
				in SystemAPI.Query<RefRO<VehicleSpeed>, RefRO<PhysicsCollider>, RefRO<PhysicsVelocity>, RefRO<LocalTransform>>()
					.WithAll<Vehicle>())
			{
				RigidTransform vehicle = new RigidTransform(transform.ValueRO.Rotation, transform.ValueRO.Position);
				FindBrokenPosts(ref state, speed.ValueRO.TopSpeed, in collider.ValueRO, velocity.ValueRO.Linear, vehicle, travelTime, brokenPosts);
			}

			// Applied now and not through a command buffer, as the joints must be gone for the physics step that follows.
			for (int i = 0; i < brokenPosts.Length; i++)
			{
				// Two vehicles can break the same post.
				if (state.EntityManager.IsComponentEnabled<BreakablePost>(brokenPosts[i]))
				{
					state.EntityManager.SetComponentEnabled<BreakablePost>(brokenPosts[i], false);
					state.EntityManager.DestroyEntity(state.EntityManager.GetComponentData<BreakablePost>(brokenPosts[i]).Joint);

					PhysicsMass mass = state.EntityManager.GetComponentData<PhysicsMass>(brokenPosts[i]);
					mass.InverseMass *= FloorPropSpawnSystem.BROKEN_INVERSE_MASS_FACTOR;
					mass.InverseInertia *= FloorPropSpawnSystem.BROKEN_INVERSE_MASS_FACTOR;
					state.EntityManager.SetComponentData(brokenPosts[i], mass);
				}
			}
		}
		#endregion System Virtuals

		#region Internal Methods
		private void FindBrokenPosts(ref SystemState state, float topSpeed, in PhysicsCollider vehicleCollider, float3 velocity,
			RigidTransform vehicle, float travelTime, NativeList<Entity> brokenPosts)
		{
			Aabb bounds = vehicleCollider.Value.Value.CalculateAabb();
			float vehicleRadius = math.length(bounds.Center) + math.length(bounds.Extents);

			// The post is anchored to the ground, so its own velocity is only a vibration of the joint.
			float speed = math.length(velocity);

			foreach ((RefRO<BreakablePost> post, RefRO<PhysicsCollider> collider, RefRO<LocalTransform> transform, Entity entity)
				in SystemAPI.Query<RefRO<BreakablePost>, RefRO<PhysicsCollider>, RefRO<LocalTransform>>().WithEntityAccess())
			{
				// A vehicle that touches a post and drives away from it does not break it.
				if (speed < topSpeed * post.ValueRO.BreakSpeedRatio
					|| math.dot(velocity, transform.ValueRO.Position - vehicle.pos) <= 0.0f
					|| math.distance(transform.ValueRO.Position, vehicle.pos) > vehicleRadius + FloorPropSpawnSystem.POST_HEIGHT + speed * travelTime)
				{
					continue;
				}

				// In the space of the vehicle.
				RigidTransform fromWorld = math.inverse(vehicle);
				float3 start = math.transform(fromWorld, transform.ValueRO.Position);
				float3 end = start + math.rotate(fromWorld, velocity * -travelTime);
				quaternion orientation = math.mul(fromWorld.rot, transform.ValueRO.Rotation);
				ColliderCastInput input = new ColliderCastInput(collider.ValueRO.Value, start, end, orientation);

				if (vehicleCollider.Value.Value.CastCollider(input))
				{
					brokenPosts.Add(entity);
				}
			}
		}
		#endregion Internal Methods
		#endregion Methods
	}
}
