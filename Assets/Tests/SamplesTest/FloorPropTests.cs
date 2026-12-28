namespace Eden.Floor.Tests
{
	using System.Collections.Generic;
	using NUnit.Framework;
	using Unity.Collections;
	using Unity.Collections.LowLevel.Unsafe;
	using Unity.Entities;
	using Unity.Mathematics;
	using Unity.Physics;
	using Unity.Transforms;
	using UnityEngine;
	using Assert = NUnit.Framework.Assert;
	using BoxCollider = Unity.Physics.BoxCollider;
	using Collider = Unity.Physics.Collider;
	using TestWorld = FloorOriginShiftTests.TestWorld;

	/// <summary>
	/// Checks the posts and reeds of the infinite floor: placement, breaking speed, bending, and that they are destroyed
	/// with their tile.
	/// </summary>
	[TestFixture]
	internal sealed class FloorPropTests
	{
		#region Fields
		private const int SHIFT_DISTANCE = 8;
		private const int POSTS = 16;
		private const int CLUMPS = 8;
		private const int REEDS = 5;
		private const float TOP_SPEED = 20.0f;
		private const float VEHICLE_MASS = 1000.0f;
		private const float VEHICLE_LENGTH = 3.0f;
		private const float VEHICLE_HEIGHT = 0.8f;
		#endregion Fields

		#region Methods
		#region Placement
		[Test]
		public void Props_StandOnTheGroundOfTheirTile()
		{
			using (TestWorld world = CreateWorld(POSTS, CLUMPS))
			{
				world.UpdateStep(0);
				List<Entity> tiles = GetEntities<FloorTileCoordinate>(world);
				Assert.AreEqual(9, tiles.Count);

				// Some are left out near a post or the vehicle.
				int postCount = GetEntities<BreakablePost>(world).Count;
				int segmentCount = GetEntities<ReedSegment>(world).Count;
				Assert.That(postCount, Is.InRange(9 * POSTS * 9 / 10, 9 * POSTS));
				Assert.That(segmentCount, Is.InRange(9 * CLUMPS * REEDS * 3 * 9 / 10, 9 * CLUMPS * REEDS * 3));
				Assert.AreEqual(postCount + segmentCount, GetEntities<PhysicsJoint>(world).Count);
				List<Entity> posts = GetEntities<BreakablePost>(world);

				for (int i = 0; i < posts.Count; i++)
				{
					float bottom = GetPosition(world, posts[i]).y - FloorPropSpawnSystem.POST_HEIGHT * 0.5f;
					Assert.Less(math.abs(bottom), 0.11f, "a post is not on the ground");
				}
			}
		}

		[Test]
		public void Props_AreTheSameWhenATileIsLoadedAgain()
		{
			using (TestWorld world = CreateWorld(POSTS, 0))
			{
				world.UpdateStep(0);
				List<float3> before = GetPostsOfTile(world, new int2(-1, 1));
				Assert.Greater(before.Count, 0);

				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(700.0f, 0.0f, 64.0f));
				world.UpdateStep(1);
				Assert.AreEqual(0, GetPostsOfTile(world, new int2(-1, 1)).Count, "the posts are still there without their tile");

				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(64.0f, 0.0f, 64.0f));
				world.UpdateStep(2);
				world.UpdateUntilBuilt();
				world.UpdateStep(3);
				List<float3> after = GetPostsOfTile(world, new int2(-1, 1));
				Assert.AreEqual(before.Count, after.Count);

				for (int i = 0; i < before.Count; i++)
				{
					Assert.Less(math.distance(before[i], after[i]), 0.01f);
				}
			}
		}
		#endregion Placement

		#region Joints
		/// <summary>
		/// The limit is half of the top speed: 10 m/s.
		/// </summary>
		[TestCase(3.0f, false)]
		[TestCase(9.5f, false)]
		[TestCase(10.5f, true)]
		[TestCase(20.0f, true)]
		public void Post_BreaksFromHalfTheTopSpeed(float speed, bool isExpectedToBreak)
		{
			using (TestWorld world = CreateWorld(POSTS, 0))
			using (BlobAssetReference<Collider> collider = CreateVehicleCollider())
			{
				world.UpdateStep(0);
				Entity post = FindClearTarget<BreakablePost>(world);
				float3 start = GetPosition(world, post);
				Entity joint = world.Entities.GetComponentData<BreakablePost>(post).Joint;
				LaunchVehicle(world, collider, start, speed);
				float maxMove = 0.0f;
				float maxTilt = 0.0f;

				for (int i = 1; i < 60; i++)
				{
					world.UpdateStep(i);
					maxMove = math.max(maxMove, math.distance(GetPosition(world, post), start));
					maxTilt = math.max(maxTilt, GetTilt(world, post));
				}

				float finalSpeed = world.Entities.GetComponentData<PhysicsVelocity>(world.Vehicle).Linear.x;
				TestContext.WriteLine($"{speed} m/s: post moved {maxMove:f3} m, tilted {maxTilt:f1} degrees, vehicle leaves at {finalSpeed:f2} m/s");
				Assert.AreEqual(isExpectedToBreak, world.Entities.Exists(joint) == false, "joint");
				Assert.AreEqual(isExpectedToBreak, world.Entities.IsComponentEnabled<BreakablePost>(post) == false, "state of the post");

				if (isExpectedToBreak)
				{
					Assert.Greater(maxMove, 1.0f, "the post is not thrown");
					Assert.Greater(finalSpeed, speed * 0.9f, "the post stopped the vehicle");
				}
				else
				{
					Assert.Less(maxMove, 0.15f, "the joint does not hold the post");
					Assert.Less(finalSpeed, speed * 0.1f, "the vehicle went through the post");
				}
			}
		}

		[Test]
		public void Post_HoldsWhenATouchingVehicleDrivesAway()
		{
			using (TestWorld world = CreateWorld(POSTS, 0))
			using (BlobAssetReference<Collider> collider = CreateVehicleCollider())
			{
				world.UpdateStep(0);
				Entity post = FindClearTarget<BreakablePost>(world);
				LaunchVehicle(world, collider, GetPosition(world, post), -15.0f);

				// The front touches the post.
				LocalTransform transform = world.Entities.GetComponentData<LocalTransform>(world.Vehicle);
				transform.Position.x += 1.45f;
				world.Entities.SetComponentData(world.Vehicle, transform);
				world.UpdateStep(1);
				world.UpdateStep(2);
				Assert.IsTrue(world.Entities.IsComponentEnabled<BreakablePost>(post));
			}
		}

		[TestCase(5.0f)]
		[TestCase(20.0f)]
		public void Reed_BendsAndStraightensUp(float speed)
		{
			using (TestWorld world = CreateWorld(0, CLUMPS))
			using (BlobAssetReference<Collider> collider = CreateVehicleCollider())
			{
				world.UpdateStep(0);
				int jointCount = GetEntities<PhysicsJoint>(world).Count;

				// The first segment is the one at the ground.
				Entity segment = GetEntities<ReedSegment>(world)[0];
				float3 start = GetPosition(world, segment);
				LaunchVehicle(world, collider, start, speed);
				float maxTilt = 0.0f;
				float maxMove = 0.0f;

				float finalSpeed = 0.0f;
				float finalTilt = 0.0f;
				int step = 1;

				while (GetPosition(world, world.Vehicle).x < start.x + 6.0f)
				{
					Assert.Less(step, 300, "the reeds stopped the vehicle");
					world.UpdateStep(step++);
					maxTilt = math.max(maxTilt, GetTilt(world, segment));
					maxMove = math.max(maxMove, math.distance(GetPosition(world, segment), start));
				}

				finalSpeed = world.Entities.GetComponentData<PhysicsVelocity>(world.Vehicle).Linear.x;

				// Out of the way, for the reeds to straighten up during 4 seconds.
				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(start.x, 50.0f, start.z));
				world.Entities.SetComponentData(world.Vehicle, new PhysicsVelocity());

				for (int i = 0; i < 240; i++)
				{
					world.UpdateStep(step++);
				}

				List<Entity> segments = GetEntities<ReedSegment>(world);

				for (int i = 0; i < segments.Count; i++)
				{
					finalTilt = math.max(finalTilt, GetTilt(world, segments[i]));
				}

				TestContext.WriteLine($"{speed} m/s: bent by {maxTilt:f1} degrees, {finalTilt:f2} at the end, vehicle leaves at {finalSpeed:f2} m/s");
				Assert.Greater(maxTilt, 30.0f, "the reed does not bend");
				Assert.Less(maxMove, 1.0f, "the reed is torn off");
				Assert.Less(math.distance(GetPosition(world, segment), start), 0.01f, "the reed does not come back to its place");
				Assert.Less(finalTilt, 3.0f, "a reed does not straighten up");
				Assert.Greater(finalSpeed, speed * 0.85f, "the reeds stopped the vehicle");
				Assert.AreEqual(jointCount, GetEntities<PhysicsJoint>(world).Count);
			}
		}

		[Test]
		public void Props_StayInPlaceWhenTheOriginShifts()
		{
			using (TestWorld world = CreateWorld(POSTS, CLUMPS))
			{
				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(1020.0f, 0.0f, 64.0f));
				world.UpdateStep(0);
				world.UpdateUntilBuilt();
				world.UpdateStep(1);
				Entity post = GetEntities<BreakablePost>(world)[0];
				Entity segment = GetEntities<ReedSegment>(world)[0];
				float3 postPosition = GetPosition(world, post);
				float3 segmentPosition = GetPosition(world, segment);

				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(1030.0f, 0.0f, 64.0f));
				float3 offset = new float3(-SHIFT_DISTANCE * FloorTileBuildJob.TILE_SIZE, 0.0f, 0.0f);

				for (int i = 2; i < 30; i++)
				{
					world.UpdateStep(i);
					Assert.Less(math.distance(postPosition + offset, GetPosition(world, post)), 0.001f, "post");
					Assert.Less(math.distance(segmentPosition + offset, GetPosition(world, segment)), 0.001f, "reed");
				}

				Assert.AreEqual(new int2(SHIFT_DISTANCE, 0), world.Entities.GetComponentData<FloorOrigin>(world.Floor).Tile);
			}
		}
		#endregion Joints

		#region Lifetime
		[Test]
		public void Props_AreDestroyedWithTheirTile()
		{
			using (TestWorld world = CreateWorld(POSTS, CLUMPS))
			{
				world.UpdateStep(0);
				Entity broken = GetEntities<BreakablePost>(world)[0];
				Entity joint = world.Entities.GetComponentData<BreakablePost>(broken).Joint;

				// A broken post that went to another tile goes with its own one.
				world.Entities.DestroyEntity(joint);
				world.Entities.SetComponentEnabled<BreakablePost>(broken, false);
				world.Entities.SetComponentData(broken, LocalTransform.FromPosition(700.0f, 5.0f, 64.0f));

				List<Entity> old = GetEntities<PhysicsMass>(world);
				old.AddRange(GetEntities<PhysicsJoint>(world));
				Assert.Greater(old.Count, 1000);

				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(700.0f, 0.0f, 64.0f));
				world.UpdateStep(1);

				for (int i = 0; i < old.Count; i++)
				{
					Assert.IsFalse(world.Entities.Exists(old[i]), "a prop or a joint is still there without its tile");
				}

				world.Entities.DestroyEntity(world.Floor);
				world.UpdateStep(2);
				CheckNoProps(world);
			}
		}

		[Test]
		public void Props_AreRemovedWithTheirSettings()
		{
			using (TestWorld world = CreateWorld(POSTS, CLUMPS))
			{
				world.UpdateStep(0);

				// The joint of a broken post is already destroyed.
				Entity broken = GetEntities<BreakablePost>(world)[0];
				world.Entities.DestroyEntity(world.Entities.GetComponentData<BreakablePost>(broken).Joint);
				world.Entities.SetComponentEnabled<BreakablePost>(broken, false);
				using EntityQuery query = world.Entities.CreateEntityQuery(typeof(FloorPropSettings));
				world.Entities.DestroyEntity(query);
				world.UpdateStep(1);
				CheckNoProps(world);
				Assert.AreEqual(9, GetEntities<FloorTileCoordinate>(world).Count, "the tiles have to stay");
			}
		}

		[Test]
		public void Props_DoNotLeak()
		{
			NativeLeakDetectionMode previousMode = NativeLeakDetection.Mode;
			NativeLeakDetection.Mode = NativeLeakDetectionMode.EnabledWithStackTrace;

			try
			{
				// The first run fills caches that live as long as the domain.
				LoadMoveAndDestroy();
				UnsafeUtility.ForgiveLeaks();

				LoadMoveAndDestroy();
				Assert.AreEqual(0, UnsafeUtility.CheckForLeaks());
			}
			finally
			{
				NativeLeakDetection.Mode = previousMode;
			}
		}
		#endregion Lifetime

		#region Internal Methods
		private static void LoadMoveAndDestroy()
		{
			using (TestWorld world = CreateWorld(POSTS, CLUMPS))
			{
				world.UpdateStep(0);
				world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(700.0f, 0.0f, 64.0f));
				world.UpdateStep(1);
				world.UpdateStep(2);
			}
		}

		private static TestWorld CreateWorld(int posts, int clumps)
		{
			TestWorld world = new TestWorld(SHIFT_DISTANCE, true, typeof(FloorPropSpawnSystem), typeof(FloorPostBreakSystem));
			Entity settings = world.Entities.CreateEntity();
			world.Entities.AddComponentData(settings, new FloorPropSettings
			{
				Seed = 1u,
				PostsPerTile = posts,
				BreakSpeedRatio = 0.5f,
				ReedClumpsPerTile = clumps,
				ReedsPerClump = REEDS,
				ReedFrequency = 6.0f,
				ReedDampingRatio = 1.0f
			});
			world.Entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(64.0f, 0.0f, 64.0f));
			world.UpdateUntilBuilt();
			return world;
		}

		private static BlobAssetReference<Collider> CreateVehicleCollider()
		{
			return BoxCollider.Create(new BoxGeometry
			{
				Center = float3.zero,
				Orientation = quaternion.identity,
				Size = new float3(VEHICLE_LENGTH, VEHICLE_HEIGHT, 1.6f),
				BevelRadius = 0.05f
			});
		}

		/// <summary>
		/// Slides towards the target along x, above the ground.
		/// </summary>
		private static void LaunchVehicle(TestWorld world, BlobAssetReference<Collider> collider, float3 target, float speed)
		{
			float3 position = new float3(target.x - VEHICLE_LENGTH * 0.5f - 1.5f, VEHICLE_HEIGHT * 0.5f + 0.25f, target.z);
			EntityManager entities = world.Entities;
			entities.SetComponentData(world.Vehicle, LocalTransform.FromPosition(position));
			entities.AddComponentData(world.Vehicle, new LocalToWorld { Value = float4x4.Translate(position) });
			entities.AddComponentData(world.Vehicle, new Vehicle());
			entities.AddComponentData(world.Vehicle, new VehicleSpeed { TopSpeed = TOP_SPEED });
			entities.AddComponentData(world.Vehicle, new PhysicsCollider { Value = collider });
			entities.AddComponentData(world.Vehicle, PhysicsMass.CreateDynamic(collider.Value.MassProperties, VEHICLE_MASS));
			entities.AddComponentData(world.Vehicle, new PhysicsVelocity { Linear = new float3(speed, 0.0f, 0.0f) });
			entities.AddComponentData(world.Vehicle, new PhysicsGravityFactor { Value = 0.0f });
			entities.AddSharedComponent(world.Vehicle, new PhysicsWorldIndex());
		}

		/// <summary>
		/// A post that no other one hides from a vehicle that comes along x, nor follows closely.
		/// </summary>
		private static Entity FindClearTarget<T>(TestWorld world) where T : unmanaged, IComponentData
		{
			List<Entity> candidates = GetEntities<T>(world);

			for (int i = 0; i < candidates.Count; i++)
			{
				float3 position = GetPosition(world, candidates[i]);
				bool isClear = math.all(position.xz > 10.0f & position.xz < 100.0f);

				for (int j = 0; j < candidates.Count; j++)
				{
					float3 offset = GetPosition(world, candidates[j]) - position;
					isClear &= i == j || math.abs(offset.z) > 3.0f || offset.x < -8.0f || offset.x > 25.0f;
				}

				if (isClear)
				{
					return candidates[i];
				}
			}

			Assert.Fail("there is no clear target");
			return Entity.Null;
		}

		private static List<Entity> GetEntities<T>(TestWorld world)
		{
			// Broken posts included.
			using EntityQueryBuilder builder = new EntityQueryBuilder(Allocator.Temp);
			using EntityQuery query = builder.WithAll<T>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build(world.Entities);
			using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
			return new List<Entity>(entities.ToArray());
		}

		private static List<float3> GetPostsOfTile(TestWorld world, int2 tile)
		{
			List<float3> positions = new List<float3>();
			List<Entity> posts = GetEntities<BreakablePost>(world);
			FloorOrigin origin = world.Entities.GetComponentData<FloorOrigin>(world.Floor);

			for (int i = 0; i < posts.Count; i++)
			{
				float3 position = GetPosition(world, posts[i]);

				if (math.all(origin.GetTile(position.xz) == tile))
				{
					positions.Add(position);
				}
			}

			positions.Sort((a, b) => a.x.CompareTo(b.x));
			return positions;
		}

		private static float3 GetPosition(TestWorld world, Entity entity)
		{
			return world.Entities.GetComponentData<LocalTransform>(entity).Position;
		}

		private static float GetTilt(TestWorld world, Entity entity)
		{
			return math.degrees(math.acos(math.clamp(world.Entities.GetComponentData<LocalTransform>(entity).Up().y, -1.0f, 1.0f)));
		}

		private static void CheckNoProps(TestWorld world)
		{
			Assert.AreEqual(0, GetEntities<BreakablePost>(world).Count, "posts");
			Assert.AreEqual(0, GetEntities<ReedSegment>(world).Count, "reeds");
			Assert.AreEqual(0, GetEntities<PhysicsJoint>(world).Count, "joints");
		}
		#endregion Internal Methods
		#endregion Methods
	}
}
