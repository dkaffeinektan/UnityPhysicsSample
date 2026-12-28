namespace Eden.Floor
{
	using Unity.Burst;
	using Unity.Entities;
	using Unity.Mathematics;
	using Unity.Physics;
	using Unity.Physics.Systems;
	using Unity.Transforms;
	using UnityEngine;

	/// <summary>
	/// Keeps the active vehicle near the origin of the world, where floats are precise: when it gets too far, everything is
	/// moved back by a whole number of tiles. Such a move is exact near the vehicle, where nothing changes.
	/// </summary>
	/// <remarks>
	/// Any new state that stores a world position between two steps has to be moved here as well. The buffer of the graphical
	/// interpolation does not, as physics fills it again later in the same step. Not covered, as nothing uses them with the
	/// floor: GameObjects other than the main camera, motion vectors, and what is loaded or instantiated at an absolute
	/// position after a shift, such as a sub scene or a joint attached to the world.
	/// </remarks>
	[UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
	[UpdateBefore(typeof(FloorTileStreamingSystem))]
	[UpdateBefore(typeof(VehicleSideFlipSystem))]
	[UpdateBefore(typeof(PhysicsSystemGroup))]
	[BurstCompile]
	internal partial struct FloorOriginShiftSystem : ISystem
	{
		#region Methods
		#region System Virtuals
		[BurstCompile]
		public void OnCreate(ref SystemState state)
		{
			state.RequireForUpdate<InfiniteFloorSettings>();
			state.RequireForUpdate<FloorOrigin>();
			state.RequireForUpdate<ActiveVehicle>();
		}

		// Not compiled by Burst, because of the transform of the camera.
		public void OnUpdate(ref SystemState state)
		{
			RefRW<FloorOrigin> origin = SystemAPI.GetSingletonRW<FloorOrigin>();
			int2 tile = origin.ValueRO.Tile;

			foreach (RefRO<LocalTransform> transform in SystemAPI.Query<RefRO<LocalTransform>>().WithAll<ActiveVehicle>())
			{
				tile = origin.ValueRO.GetTile(transform.ValueRO.Position.xz);
				break;
			}

			int distance = math.cmax(math.abs(tile - origin.ValueRO.Tile));

			if (distance < SystemAPI.GetSingleton<InfiniteFloorSettings>().OriginShiftDistance)
			{
				return;
			}

			float3 offset = -origin.ValueRO.GetPosition(tile);
			origin.ValueRW.Tile = tile;

			state.Dependency = new MoveRootsJob { Offset = offset }.ScheduleParallel(state.Dependency);
			state.Dependency = new MoveMatricesJob { Offset = offset }.ScheduleParallel(state.Dependency);
			state.Dependency = new MoveWorldJointsJob { Offset = offset }.ScheduleParallel(state.Dependency);
			MoveSideFlips(ref state, offset);
			MoveCamera(ref state, offset);
		}
		#endregion System Virtuals

		#region Internal Methods
		private void MoveSideFlips(ref SystemState state, float3 offset)
		{
			foreach (RefRW<VehicleSideFlip> sideFlip in SystemAPI.Query<RefRW<VehicleSideFlip>>()
				.WithOptions(EntityQueryOptions.IncludeDisabledEntities))
			{
				sideFlip.ValueRW.StartPivot += offset;
			}
		}

		private void MoveCamera(ref SystemState state, float3 offset)
		{
			foreach ((RefRO<MainCamera> camera, RefRW<CameraSmoothTrackSettings> track)
				in SystemAPI.Query<RefRO<MainCamera>, RefRW<CameraSmoothTrackSettings>>())
			{
				track.ValueRW.OldPositionTo += offset;
				Transform transform = camera.ValueRO.Transform.Value;

				if (transform != null)
				{
					transform.position += (Vector3)offset;
				}
			}
		}
		#endregion Internal Methods
		#endregion Methods

		/// <summary>
		/// Moves the entities without parent, disabled ones included as they can be enabled later.
		/// </summary>
		[BurstCompile]
		[WithNone(typeof(Parent))]
		[WithOptions(EntityQueryOptions.IncludeDisabledEntities)]
		private partial struct MoveRootsJob : IJobEntity
		{
			public float3 Offset;

			private void Execute(ref LocalTransform transform) { transform.Position += Offset; }
		}

		/// <summary>
		/// Moves all the matrices, children included: the physics step reads them before they are computed again, and static
		/// entities may have nothing else.
		/// </summary>
		[BurstCompile]
		[WithOptions(EntityQueryOptions.IncludeDisabledEntities)]
		private partial struct MoveMatricesJob : IJobEntity
		{
			public float3 Offset;

			private void Execute(ref LocalToWorld localToWorld) { localToWorld.Value.c3.xyz += Offset; }
		}

		/// <summary>
		/// Moves the anchors attached to the world, which are world positions. The others are local to a body that moves.
		/// </summary>
		[BurstCompile]
		[WithOptions(EntityQueryOptions.IncludeDisabledEntities)]
		private partial struct MoveWorldJointsJob : IJobEntity
		{
			public float3 Offset;

			private void Execute(ref PhysicsJoint joint, in PhysicsConstrainedBodyPair pair)
			{
				if (pair.EntityA == Entity.Null)
				{
					BodyFrame frame = joint.BodyAFromJoint;
					frame.Position += Offset;
					joint.BodyAFromJoint = frame;
				}

				if (pair.EntityB == Entity.Null)
				{
					BodyFrame frame = joint.BodyBFromJoint;
					frame.Position += Offset;
					joint.BodyBFromJoint = frame;
				}
			}
		}	}
}
