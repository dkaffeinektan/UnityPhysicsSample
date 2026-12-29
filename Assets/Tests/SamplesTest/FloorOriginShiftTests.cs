namespace Eden.Floor.Tests
{
	using System;
	using System.Collections.Generic;
	using System.Diagnostics;
	using System.Text.RegularExpressions;
	using System.Threading;
	using NUnit.Framework;
	using Unity.Collections;
	using Unity.Core;
	using Unity.Entities;
	using Unity.Mathematics;
	using Unity.Physics;
	using Unity.Physics.GraphicsIntegration;
	using Unity.Physics.Systems;
	using Unity.Transforms;
	using UnityEngine;
	using UnityEngine.TestTools;
	using Assert = NUnit.Framework.Assert;
	using Collider = Unity.Physics.Collider;
	using Object = UnityEngine.Object;
	using RaycastHit = Unity.Physics.RaycastHit;
	using SphereCollider = Unity.Physics.SphereCollider;

	/// <summary>
	/// Checks that moving the origin of the infinite floor changes nothing relative to the vehicle: every stored position
	/// moves by the same exact amount, the ground stays the same, and so does the physics.
	/// </summary>
	[TestFixture]
	internal sealed class FloorOriginShiftTests
	{
		#region Fields
		private const float TILE_SIZE = FloorTileBuildJob.TILE_SIZE;
		private const float STEP = 1.0f / 60.0f;
		private const int SHIFT_DISTANCE = 8;
		private const int BUILD_TIMEOUT_MS = 20000;

		private static readonly FloorNoise NOISE = new FloorNoise
		{
			Seed = 1u,
			Amplitude = 0.1f,
			CharacteristicDistance = 64.0f
		};
		#endregion Fields

		#region Methods
		[TestCase(1025.3f, -70.7f, 8, -1)]
		[TestCase(-900.1f, 3000.6f, -8, 23)]
		public void Shift_MovesEverythingByTheSameWholeTiles(float x, float z, int tileX, int tileZ)
		{
			using (TestWorld world = new TestWorld(SHIFT_DISTANCE, isPhysicsOn: false))
			{
				EntityManager entities = world.Entities;
				float3 position = new float3(x, 1.0f, z);
				float3 offset = new float3(tileX, 0.0f, tileZ) * -TILE_SIZE;
				entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(position));
				entities.AddComponentData(world.Vehicle, new VehicleSideFlip { StartPivot = position });

				Entity child = entities.CreateEntity();
				entities.AddComponentData(child, new Parent { Value = world.Vehicle });
				entities.AddComponentData(child, LocalTransform.FromPosition(1.0f, 2.0f, 3.0f));
				entities.AddComponentData(child, new LocalToWorld { Value = float4x4.Translate(position) });

				Entity disabled = entities.CreateEntity(typeof(Disabled));
				entities.AddComponentData(disabled, LocalTransform.FromPosition(position));

				Entity matrixOnly = entities.CreateEntity();
				entities.AddComponentData(matrixOnly, new LocalToWorld { Value = float4x4.Translate(position) });

				GameObject cameraObject = new GameObject("FloorOriginShiftTests");

				try
				{
					cameraObject.transform.position = position;
					cameraObject.AddComponent<OriginShiftedTransform>();
					Entity camera = entities.CreateEntity();
					entities.AddComponentData(camera, new MainCamera { Transform = cameraObject.transform });
					entities.AddComponentData(camera, new CameraSmoothTrackSettings { OldPositionTo = position });

					world.UpdateShift();

					// Strictly equal, without any tolerance.
					float3 expected = position + offset;
					Assert.AreEqual(new int2(tileX, tileZ), entities.GetComponentData<FloorOrigin>(world.Floor).Tile);
					Assert.IsTrue(math.all(expected.xz >= 0.0f & expected.xz < TILE_SIZE), "the vehicle is not in the first tile");
					Assert.AreEqual(expected, entities.GetComponentData<LocalTransform>(world.Vehicle).Position, "vehicle");
					Assert.AreEqual(expected, entities.GetComponentData<VehicleSideFlip>(world.Vehicle).StartPivot, "side flip");
					Assert.AreEqual(new float3(1.0f, 2.0f, 3.0f), entities.GetComponentData<LocalTransform>(child).Position, "child");
					Assert.AreEqual(expected, entities.GetComponentData<LocalToWorld>(child).Position, "matrix of the child");
					Assert.AreEqual(expected, entities.GetComponentData<LocalTransform>(disabled).Position, "disabled entity");
					Assert.AreEqual(expected, entities.GetComponentData<LocalToWorld>(matrixOnly).Position, "matrix only");
					Assert.AreEqual(expected, entities.GetComponentData<CameraSmoothTrackSettings>(camera).OldPositionTo, "look-at point");
					Assert.AreEqual(expected, (float3)cameraObject.transform.position, "camera");

					// The vehicle is near the origin now: nothing moves anymore.
					world.UpdateShift();
					Assert.AreEqual(expected, entities.GetComponentData<LocalTransform>(world.Vehicle).Position);
				}
				finally
				{
					Object.DestroyImmediate(cameraObject);
				}
			}
		}

		[Test]
		public void Shift_MovesOnlyTheJointAnchorsAttachedToTheWorld()
		{
			using (TestWorld world = new TestWorld(SHIFT_DISTANCE, isPhysicsOn: false))
			{
				float3 position = new float3(1025.3f, 1.0f, -70.7f);
				float3 expected = position + new float3(-8.0f, 0.0f, 1.0f) * TILE_SIZE;
				float3 local = new float3(1.0f, 2.0f, 3.0f);
				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(position));
				Entity body = world.Entities.CreateEntity();

				Entity worldOnA = AddJoint(world.Entities, Entity.Null, position, world.Vehicle, local);
				Entity worldOnB = AddJoint(world.Entities, world.Vehicle, local, Entity.Null, position);
				Entity betweenBodies = AddJoint(world.Entities, world.Vehicle, local, body, position);
				Entity disabled = AddJoint(world.Entities, world.Vehicle, local, Entity.Null, position);
				world.Entities.AddComponent<Disabled>(disabled);

				world.UpdateShift();
				CheckJoint(world.Entities, worldOnA, expected, local);
				CheckJoint(world.Entities, worldOnB, local, expected);
				CheckJoint(world.Entities, betweenBodies, local, position);
				CheckJoint(world.Entities, disabled, local, expected);
			}
		}

		[Test]
		public void Shift_WaitsForTheDistance()
		{
			using (TestWorld world = new TestWorld(SHIFT_DISTANCE, isPhysicsOn: false))
			{
				float3 position = new float3(SHIFT_DISTANCE * TILE_SIZE - 0.1f, 0.0f, 0.0f);
				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(position));
				world.UpdateShift();
				Assert.AreEqual(position, world.Entities.GetComponentData<LocalTransform>(world.Vehicle).Position);
			}
		}

		[Test]
		public void Shift_KeepsTheTilesAndTheGround()
		{
			using (TestWorld world = new TestWorld(SHIFT_DISTANCE, isPhysicsOn: false))
			{
				// One step before the shift, then one after.
				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(SHIFT_DISTANCE * TILE_SIZE - 0.5f, 0.0f, 5.0f));
				world.UpdateUntilBuilt();
				List<Entity> tiles = world.GetTiles();
				int tileCount = tiles.Count;

				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(SHIFT_DISTANCE * TILE_SIZE + 0.5f, 0.0f, 5.0f));
				world.UpdateShift();
				world.CheckGround();

				// Those loaded after the shift have to join the previous ones.
				world.UpdateUntilBuilt();
				Assert.AreEqual(tileCount + 3, world.GetTiles().Count);
				CollectionAssert.IsSubsetOf(tiles, world.GetTiles(), "tiles were rebuilt after the shift");
				world.CheckGround();
			}
		}

		/// <summary>
		/// The settings are read again by disabling and enabling the floor, which must not change the ground of a shifted world.
		/// </summary>
		[Test]
		public void Floor_KeepsItsOriginWhenEnabledAgain()
		{
			FloorOrigin origin = new FloorOrigin { Tile = new int2(24, -8) };
			EntityManager entities = World.DefaultGameObjectInjectionWorld.EntityManager;
			using EntityQuery query = entities.CreateEntityQuery(typeof(FloorOrigin));
			LogAssert.Expect(LogType.Error, new Regex("no material"));
			LogAssert.Expect(LogType.Error, new Regex("no material"));
			GameObject floorObject = new GameObject("FloorOriginShiftTests");

			try
			{
				InfiniteFloor floor = floorObject.AddComponent<InfiniteFloor>();
				Assert.AreEqual(int2.zero, query.GetSingleton<FloorOrigin>().Tile);
				query.SetSingleton(origin);
				floor.enabled = false;
				Assert.IsTrue(query.IsEmpty);
				floor.enabled = true;
				Assert.AreEqual(origin.Tile, query.GetSingleton<FloorOrigin>().Tile);
			}
			finally
			{
				Object.DestroyImmediate(floorObject);
			}
		}

		/// <summary>
		/// A ball starts far from the origin and is shifted at the first step, or starts at the same place of the ground with
		/// the origin already there. The positions have to be strictly equal: a ball that bounces amplifies any difference.
		/// </summary>
		[Test]
		public void Shift_DoesNotChangeThePhysics()
		{
			const int STEPS = 120;
			float3[] shifted = Roll(STEPS, int2.zero);
			float3[] reference = Roll(STEPS, new int2(SHIFT_DISTANCE, 0));

			for (int i = 0; i < STEPS; i++)
			{
				Assert.IsTrue(shifted[i].Equals(reference[i]), $"step {i}: {shifted[i]} instead of {reference[i]}");
			}

			Assert.Greater(reference[STEPS - 1].x - reference[0].x, 40.0f, "the ball does not roll");
			Assert.Less(reference[STEPS - 1].x, TILE_SIZE, "the ball leaves the tile, whose neighbours load in any order");
		}

		/// <summary>
		/// The vehicle swings from the world and tows a second body, with the same comparison as the ball.
		/// </summary>
		[TestCase(true)]
		[TestCase(false)]
		public void Shift_DoesNotChangeTheJoints(bool isWorldOnSideA)
		{
			const int STEPS = 120;
			float3[] shifted = Swing(STEPS, int2.zero, isWorldOnSideA);
			float3[] reference = Swing(STEPS, new int2(SHIFT_DISTANCE, 0), isWorldOnSideA);

			for (int i = 0; i < shifted.Length; i++)
			{
				Assert.IsTrue(shifted[i].Equals(reference[i]), $"position {i}: {shifted[i]} instead of {reference[i]}");
			}
		}

		#region Internal Methods
		/// <returns>The positions of the vehicle and of the towed body, for each step.</returns>
		private static float3[] Swing(int steps, int2 startOrigin, bool isWorldOnSideA)
		{
			const float ARM = 2.0f;
			float3[] positions = new float3[steps * 2];

			using (TestWorld world = new TestWorld(SHIFT_DISTANCE, isPhysicsOn: true))
			using (BlobAssetReference<Collider> collider = SphereCollider.Create(new SphereGeometry { Radius = 0.5f }))
			{
				// Representable exactly in both worlds, and high enough to stay above the ground.
				float3 anchor = new float3((SHIFT_DISTANCE - startOrigin.x) * TILE_SIZE + 10.5f, 8.0f, 64.25f);
				float3 arm = new float3(0.0f, ARM, 0.0f);
				EntityManager entities = world.Entities;
				entities.SetComponentData(world.Floor, new FloorOrigin { Tile = startOrigin });
				entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(anchor - arm));
				world.UpdateUntilBuilt();

				Entity towed = entities.CreateEntity();
				AddBody(entities, world.Vehicle, collider, anchor - arm, new float3(4.0f, 0.0f, 1.0f));
				AddBody(entities, towed, collider, anchor - 2.0f * arm, float3.zero);
				Entity joint = isWorldOnSideA
					? AddJoint(entities, Entity.Null, anchor, world.Vehicle, arm)
					: AddJoint(entities, world.Vehicle, arm, Entity.Null, anchor);
				AddJoint(entities, world.Vehicle, float3.zero, towed, arm);
				float maxTravel = 0.0f;

				for (int i = 0; i < steps; i++)
				{
					world.UpdateStep(i);
					LocalTransform vehicle = entities.GetComponentData<LocalTransform>(world.Vehicle);
					float3 towedPosition = entities.GetComponentData<LocalTransform>(towed).Position;
					positions[i * 2] = vehicle.Position;
					positions[i * 2 + 1] = towedPosition;

					PhysicsJoint current = entities.GetComponentData<PhysicsJoint>(joint);
					float3 currentAnchor = isWorldOnSideA ? current.BodyAFromJoint.Position : current.BodyBFromJoint.Position;
					Assert.Less(math.distance(vehicle.TransformPoint(arm), currentAnchor), 0.1f, $"the world joint is broken, step {i}");
					Assert.AreEqual(ARM, math.distance(towedPosition, vehicle.Position), 0.1f, $"the towing joint is broken, step {i}");
					maxTravel = math.max(maxTravel, math.distance(vehicle.Position, currentAnchor - arm));
				}

				Assert.Greater(maxTravel, 0.5f, "the vehicle does not swing");
				Assert.AreEqual(new int2(SHIFT_DISTANCE, 0), entities.GetComponentData<FloorOrigin>(world.Floor).Tile);
			}

			return positions;
		}

		private static void AddBody(EntityManager entities, Entity entity, BlobAssetReference<Collider> collider, float3 position, float3 velocity)
		{
			LocalTransform transform = LocalTransform.FromPosition(position);
			entities.AddComponentData(entity, transform);
			entities.AddComponentData(entity, new LocalToWorld { Value = transform.ToMatrix() });
			entities.AddComponentData(entity, new PhysicsCollider { Value = collider });
			entities.AddComponentData(entity, PhysicsMass.CreateDynamic(collider.Value.MassProperties, 1000.0f));
			entities.AddComponentData(entity, new PhysicsVelocity { Linear = velocity });
			entities.AddSharedComponent(entity, new PhysicsWorldIndex());
		}

		private static Entity AddJoint(EntityManager entities, Entity bodyA, float3 anchorA, Entity bodyB, float3 anchorB)
		{
			Entity entity = entities.CreateEntity();
			entities.AddComponentData(entity, new PhysicsConstrainedBodyPair(bodyA, bodyB, false));
			entities.AddComponentData(entity, PhysicsJoint.CreateBallAndSocket(anchorA, anchorB));
			entities.AddSharedComponent(entity, new PhysicsWorldIndex());
			return entity;
		}

		private static void CheckJoint(EntityManager entities, Entity entity, float3 expectedA, float3 expectedB)
		{
			PhysicsJoint joint = entities.GetComponentData<PhysicsJoint>(entity);
			Assert.AreEqual(expectedA, joint.BodyAFromJoint.Position, "anchor A");
			Assert.AreEqual(expectedB, joint.BodyBFromJoint.Position, "anchor B");
		}

		private static float3[] Roll(int steps, int2 startOrigin)
		{
			float3[] positions = new float3[steps];

			using (TestWorld world = new TestWorld(SHIFT_DISTANCE, isPhysicsOn: true))
			using (BlobAssetReference<Collider> collider = SphereCollider.Create(new SphereGeometry { Radius = 0.5f }))
			{
				// Representable exactly in both worlds.
				float3 start = new float3((SHIFT_DISTANCE - startOrigin.x) * TILE_SIZE + 10.5f, 0.75f, 64.25f);
				EntityManager entities = world.Entities;
				entities.SetComponentData(world.Floor, new FloorOrigin { Tile = startOrigin });
				entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(start));
				world.UpdateUntilBuilt();

				AddBody(entities, world.Vehicle, collider, start, new float3(40.0f, 0.0f, 3.0f));
				entities.AddComponentData(world.Vehicle, new PhysicsGraphicalSmoothing { ApplySmoothing = 1 });
				entities.AddComponentData(world.Vehicle, new PhysicsGraphicalInterpolationBuffer
				{
					PreviousTransform = new RigidTransform(quaternion.identity, start)
				});

				for (int i = 0; i < steps; i++)
				{
					world.UpdateStep(i);
					positions[i] = entities.GetComponentData<LocalTransform>(world.Vehicle).Position;

					float3 previous = entities.GetComponentData<PhysicsGraphicalInterpolationBuffer>(world.Vehicle).PreviousTransform.pos;
					Assert.Less(math.distance(positions[i], previous), 1.0f, $"the smoothing would streak, step {i}");
				}

				Assert.AreEqual(new int2(SHIFT_DISTANCE, 0), entities.GetComponentData<FloorOrigin>(world.Floor).Tile);
			}

			return positions;
		}
		#endregion Internal Methods
		#endregion Methods

		/// <summary>
		/// A world with a floor and a vehicle, and the systems that run in a fixed step, without the vehicle's own. Other
		/// systems can be added when physics is on.
		/// </summary>
		internal sealed class TestWorld : IDisposable
		{
			private World _world = null;
			private FixedStepSimulationSystemGroup _group = null;
			private FloorTileStreamingSystem _streaming = null;
			private SystemHandle _shift = default;

			public EntityManager Entities { get { return _world.EntityManager; } }

			public Entity Floor { get; private set; }

			public Entity Vehicle { get; private set; }

			public TestWorld(int shiftDistance, bool isPhysicsOn, params Type[] otherSystems)
			{
				_world = new World("FloorOriginShiftTests");

				if (isPhysicsOn)
				{
					CreatePhysics(otherSystems);
				}

				_shift = _world.GetOrCreateSystem<FloorOriginShiftSystem>();
				_streaming = _world.GetOrCreateSystemManaged<FloorTileStreamingSystem>();

				Floor = Entities.CreateEntity();
				Entities.AddComponentData(Floor, new FloorOrigin());
				Entities.AddComponentData(Floor, new InfiniteFloorSettings
				{
					Noise = NOISE,
					LoadRadius = 1,
					UnloadRadius = 3,
					OriginShiftDistance = shiftDistance
				});

				Vehicle = Entities.CreateEntity(typeof(ActiveVehicle), typeof(LocalTransform));
			}

			public void UpdateShift()
			{
				_shift.Update(_world.Unmanaged);
				Entities.CompleteAllTrackedJobs();
			}

			public void UpdateStep(int step)
			{
				_world.SetTime(new TimeData((step + 1) * STEP, STEP));
				_group.Update();
				Entities.CompleteAllTrackedJobs();
			}

			public void UpdateUntilBuilt()
			{
				Stopwatch watch = Stopwatch.StartNew();
				int previousCount = 0;

				do
				{
					Assert.Less(watch.ElapsedMilliseconds, BUILD_TIMEOUT_MS, "the tiles are not built");
					Thread.Sleep(1);
					previousCount = _streaming.TileCount;
					_streaming.Update();
				}
				while (_streaming.BuildCount > 0 || _streaming.TileCount != previousCount);
			}

			public List<Entity> GetTiles()
			{
				using EntityQuery query = Entities.CreateEntityQuery(typeof(PhysicsCollider), typeof(LocalTransform));
				using NativeArray<Entity> tiles = query.ToEntityArray(Allocator.Temp);
				return new List<Entity>(tiles.ToArray());
			}

			/// <summary>
			/// Each tile has the heights of the noise at its absolute position, and is at the right place.
			/// </summary>
			public void CheckGround()
			{
				const int POINT = 100;
				List<Entity> tiles = GetTiles();
				int2 originTile = Entities.GetComponentData<FloorOrigin>(Floor).Tile;
				NativeArray<FloorSample> samples = new NativeArray<FloorSample>(4, Allocator.Temp);

				for (int i = 0; i < tiles.Count; i++)
				{
					float3 position = Entities.GetComponentData<LocalTransform>(tiles[i]).Position;
					Assert.AreEqual(position, Entities.GetComponentData<LocalToWorld>(tiles[i]).Position);
					int2 tile = originTile + (int2)math.round(position.xz / TILE_SIZE);
					Assert.AreEqual((float2)(tile - originTile) * TILE_SIZE, position.xz, "a tile is off the grid");

					NOISE.SampleGrid(tile * FloorTileBuildJob.COLLIDER_QUADS + POINT, 2, FloorTileBuildJob.COLLIDER_SPACING, samples);
					float3 point = new float3(POINT, 0.0f, POINT) * FloorTileBuildJob.COLLIDER_SPACING;
					RaycastInput ray = new RaycastInput
					{
						Start = point + math.up(),
						End = point - math.up(),
						Filter = CollisionFilter.Default
					};

					bool isHit = Entities.GetComponentData<PhysicsCollider>(tiles[i]).Value.Value.CastRay(ray, out RaycastHit hit);
					Assert.IsTrue(isHit, $"hole in the tile {tile}");
					Assert.AreEqual(samples[0].Height, hit.Position.y, 1e-4f, $"height of the tile {tile}");
				}
			}

			public void Dispose()
			{
				_world.Dispose();
				OriginShiftRegistry.ResetOrigin();
			}

			#region Internal Methods
			private void CreatePhysics(Type[] otherSystems)
			{
				// The last five are not needed by the tests, but the update order of the others refers to them.
				List<Type> systems = new List<Type>
				{
					typeof(FloorOriginShiftSystem),
					typeof(FloorTileStreamingSystem),
					typeof(VehicleSideFlipSystem),
					typeof(BeginSimulationEntityCommandBufferSystem),
					typeof(TransformSystemGroup),
					typeof(ParentSystem),
					typeof(LocalToWorldSystem)
				};
				systems.AddRange(otherSystems);

				foreach (Type system in DefaultWorldInitialization.GetAllSystems(WorldSystemFilterFlags.Default))
				{
					bool isPhysics = system.Assembly == typeof(PhysicsSystemGroup).Assembly;
					bool isFixedStep = system == typeof(FixedStepSimulationSystemGroup)
						|| system == typeof(BeginFixedStepSimulationEntityCommandBufferSystem)
						|| system == typeof(EndFixedStepSimulationEntityCommandBufferSystem);

					if (isPhysics || isFixedStep)
					{
						systems.Add(system);
					}
				}

				DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(_world, systems);
				_group = _world.GetExistingSystemManaged<FixedStepSimulationSystemGroup>();

				// Each update of the group is exactly one step.
				_group.RateManager = null;
			}
			#endregion Internal Methods
		}
	}
}
