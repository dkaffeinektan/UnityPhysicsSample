namespace Eden.Floor.Tests
{
	using System;
	using System.Collections.Generic;
	using System.Diagnostics;
	using System.Threading;
	using NUnit.Framework;
	using Unity.Collections;
	using Unity.Collections.LowLevel.Unsafe;
	using Unity.Entities;
	using Unity.Mathematics;
	using Unity.Physics;
	using Unity.Transforms;
	using UnityEngine;
	using Assert = NUnit.Framework.Assert;
	using Collider = Unity.Physics.Collider;
	using MTransform = Unity.Physics.Math.MTransform;
	using Object = UnityEngine.Object;
	using RaycastHit = Unity.Physics.RaycastHit;

	/// <summary>
	/// Checks the surface of the infinite floor (shape, seams, alternated triangles), and that its streaming loads the
	/// expected tiles and releases everything.
	/// </summary>
	[TestFixture]
	internal sealed class InfiniteFloorTests
	{
		#region Fields
		private const float TILE_SIZE = FloorTileBuildJob.TILE_SIZE;
		private const float AMPLITUDE = 0.1f;
		private const float CHARACTERISTIC_DISTANCE = 64.0f;
		private const int LOAD_RADIUS = 1;
		private const int UNLOAD_RADIUS = 3;
		private const int LOADED_TILES = 9;
		private const int BUILD_TIMEOUT_MS = 20000;

		// The vertices are compared without tolerance. This one is for the raycasts: Unity Physics takes two triangles as a
		// planar quad when they are within 0.1 mm of it, which is the case of the whole floor.
		private const float BORDER_OFFSET = 0.001f;
		private const float HEIGHT_TOLERANCE = 1e-4f;

		private static readonly FloorNoise NOISE = new FloorNoise
		{
			Seed = 1u,
			Amplitude = AMPLITUDE,
			CharacteristicDistance = CHARACTERISTIC_DISTANCE
		};
		#endregion Fields

		#region Methods
		#region Surface
		[Test]
		public void Noise_HasUnitVarianceAndExpectedCorrelation()
		{
			const int POINTS = 257;
			NativeArray<FloorSample> samples = new NativeArray<FloorSample>(POINTS * POINTS, Allocator.Temp);
			NOISE.SampleGrid(new int2(-1000, 5000), POINTS, CHARACTERISTIC_DISTANCE, samples);

			double sum = 0.0d;
			double sumOfSquares = 0.0d;
			double sumOfProducts = 0.0d;
			int count = 0;

			for (int z = 0; z < POINTS; z++)
			{
				for (int x = 0; x < POINTS - 1; x++)
				{
					Assert.Less(math.abs(samples[z * POINTS + x].Height), AMPLITUDE);

					// The limiter is undone, to check the Gaussian field itself.
					double current = GetField(samples[z * POINTS + x].Height);
					double next = GetField(samples[z * POINTS + x + 1].Height);
					sum += current;
					sumOfSquares += current * current;
					sumOfProducts += current * next;
					count++;
				}
			}

			Assert.AreEqual(0.0d, sum / count, 0.05d, "mean");
			Assert.AreEqual(1.0d, sumOfSquares / count, 0.05d, "variance");
			Assert.AreEqual(math.exp(-1.0d), sumOfProducts / sumOfSquares, 0.03d, "correlation at the characteristic distance");
		}

		[Test]
		public void Noise_SlopeIsTheDerivativeOfTheHeight()
		{
			const int POINTS = 65;
			const float SPACING = 0.5f;
			NativeArray<FloorSample> samples = new NativeArray<FloorSample>(POINTS * POINTS, Allocator.Temp);
			NOISE.SampleGrid(new int2(37, -512), POINTS, SPACING, samples);

			for (int z = 8; z < POINTS - 8; z += 8)
			{
				for (int x = 8; x < POINTS - 8; x += 8)
				{
					int index = z * POINTS + x;
					float slopeX = (samples[index + 8].Height - samples[index - 8].Height) / (16.0f * SPACING);
					float slopeZ = (samples[index + 8 * POINTS].Height - samples[index - 8 * POINTS].Height) / (16.0f * SPACING);
					Assert.AreEqual(slopeX, samples[index].Slope.x, 2e-5f);
					Assert.AreEqual(slopeZ, samples[index].Slope.y, 2e-5f);
				}
			}
		}

		[Test]
		public void Triangles_AlternateAndFaceUp()
		{
			const int POINTS = 5;

			for (int z = 0; z < POINTS - 1; z++)
			{
				for (int x = 0; x < POINTS - 1; x++)
				{
					FloorTileBuildJob.GetQuadTriangles(x, z, POINTS, out int3 first, out int3 second);
					Assert.Greater(GetArea(first, POINTS), 0.0f, "the first triangle faces down");
					Assert.Greater(GetArea(second, POINTS), 0.0f, "the second triangle faces down");
					Assert.AreEqual(1.0f, GetArea(first, POINTS) + GetArea(second, POINTS), "the quad is not covered");

					int corner00 = z * POINTS + x;
					bool isRising = Contains(first, corner00) && Contains(first, corner00 + POINTS + 1);
					Assert.AreEqual(((x + z) & 1) == 0, isRising, $"diagonal of the quad ({x}, {z})");
				}
			}

			// An odd number of quads would break the alternation at the border of the tiles.
			Assert.AreEqual(257, FloorTileBuildJob.COLLIDER_POINTS);
			Assert.AreEqual(0, FloorTileBuildJob.COLLIDER_QUADS % 2);
			Assert.AreEqual(0, FloorTileBuildJob.GRAPHIC_QUADS % 2);
		}

		[TestCase(0, 0)]
		[TestCase(-1, -1)]
		[TestCase(4000, -7000)]
		public void NeighbourTiles_ShareTheSameEdges(int tileX, int tileZ)
		{
			int2 coordinate = new int2(tileX, tileZ);

			using (FloorTileBuild tile = new FloorTileBuild(in NOISE, coordinate))
			using (FloorTileBuild right = new FloorTileBuild(in NOISE, coordinate + new int2(1, 0)))
			using (FloorTileBuild forward = new FloorTileBuild(in NOISE, coordinate + new int2(0, 1)))
			{
				CheckColliderEdges(tile, right, forward);
				CheckMeshEdges(tile, right, forward);
			}
		}
		#endregion Surface

		#region Streaming
		[Test]
		public void Streaming_LoadsAndUnloadsAtTheExpectedDistances()
		{
			using (TestFloor floor = new TestFloor())
			{
				floor.Streaming.Update();
				Assert.GreaterOrEqual(floor.Streaming.TileCount, 4, "the tiles under the vehicle are not there on the first step");

				floor.UpdateUntilBuilt();
				floor.CheckTiles(int2.zero, LOADED_TILES);

				// One tile away: the first column is 2 tiles away, and is kept.
				floor.MoveVehicle(new float2(1.5f * TILE_SIZE, 1.0f));
				floor.UpdateUntilBuilt();
				floor.CheckTiles(new int2(1, 0), LOADED_TILES + 3);

				// The first column is now 3 tiles away, and is unloaded.
				floor.MoveVehicle(new float2(2.5f * TILE_SIZE, 1.0f));
				floor.UpdateUntilBuilt();
				floor.CheckTiles(new int2(2, 0), LOADED_TILES + 3);
			}
		}

		[Test]
		public void Streaming_ReleasesTheTilesWhenTheFloorIsRemoved()
		{
			using (TestFloor floor = new TestFloor())
			{
				floor.UpdateUntilBuilt();
				floor.Entities.DestroyEntity(floor.Floor);
				floor.Streaming.Update();
				Assert.AreEqual(0, floor.GetTiles().Count);
				Assert.AreEqual(0, floor.Streaming.TileCount);
				Assert.AreEqual(LOADED_TILES, floor.Streaming.PendingColliderCount, "freed before physics is rebuilt");

				floor.Streaming.Update();
				floor.Streaming.Update();
				Assert.AreEqual(0, floor.Streaming.PendingColliderCount);
			}
		}

		[Test]
		public void Streaming_DoesNotLeak()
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
		#endregion Streaming

		#region Internal Methods
		private static void LoadMoveAndDestroy()
		{
			// Unloading, then destruction of the world with tiles loaded.
			using (TestFloor floor = new TestFloor())
			{
				floor.UpdateUntilBuilt();
				floor.MoveVehicle(new float2(10.5f * TILE_SIZE, 0.0f));
				floor.UpdateUntilBuilt();
			}

			// Destruction of the world with builds running, and colliders not freed yet.
			using (TestFloor floor = new TestFloor())
			{
				floor.Streaming.Update();
				floor.MoveVehicle(new float2(-10.5f * TILE_SIZE, 0.0f));
				floor.Streaming.Update();

				// The required tiles came first, the others are built from the next update.
				floor.Streaming.Update();
				Assert.Greater(floor.Streaming.BuildCount, 0);
				Assert.Greater(floor.Streaming.PendingColliderCount, 0);
			}
		}

		private static double GetField(float height)
		{
			double limited = height / AMPLITUDE;
			return math.log((1.0d + limited) / (1.0d - limited));
		}

		private static bool Contains(int3 triangle, int index) { return math.any(triangle == index); }

		private static float GetArea(int3 triangle, int pointsPerSide)
		{
			float3 a = new float3(triangle.x % pointsPerSide, 0.0f, triangle.x / pointsPerSide);
			float3 b = new float3(triangle.y % pointsPerSide, 0.0f, triangle.y / pointsPerSide);
			float3 c = new float3(triangle.z % pointsPerSide, 0.0f, triangle.z / pointsPerSide);
			return math.cross(b - a, c - a).y * 0.5f;
		}

		private static void CheckColliderEdges(FloorTileBuild tile, FloorTileBuild right, FloorTileBuild forward)
		{
			const int POINTS = FloorTileBuildJob.COLLIDER_POINTS;
			BlobAssetReference<Collider> collider = tile.TakeCollider();
			BlobAssetReference<Collider> rightCollider = right.TakeCollider();
			BlobAssetReference<Collider> forwardCollider = forward.TakeCollider();

			float[] heights = GetColliderHeights(collider);
			float[] rightHeights = GetColliderHeights(rightCollider);
			float[] forwardHeights = GetColliderHeights(forwardCollider);

			for (int i = 0; i < POINTS; i++)
			{
				// Strictly equal, without any tolerance.
				Assert.IsTrue(heights[i * POINTS + POINTS - 1].Equals(rightHeights[i * POINTS]), $"vertex {i}, x border");
				Assert.IsTrue(heights[(POINTS - 1) * POINTS + i].Equals(forwardHeights[i]), $"vertex {i}, z border");
			}

			// The corners are left out, as they touch other tiles.
			for (int i = 1; i < POINTS - 1; i++)
			{
				float distance = i * FloorTileBuildJob.COLLIDER_SPACING;
				// A ray exactly on the border may hit only one of the two tiles, but never none.
				float2 inTile = new float2(TILE_SIZE, distance);
				float2 inNeighbour = new float2(0.0f, distance);
				Assert.IsTrue(CastRay(collider, inTile, out _) || CastRay(rightCollider, inNeighbour, out _), $"hole, x border, {distance} m");
				Assert.IsTrue(CastRay(collider, inTile.yx, out _) || CastRay(forwardCollider, inNeighbour.yx, out _), $"hole, z border, {distance} m");

				inTile.x -= BORDER_OFFSET;
				inNeighbour.x += BORDER_OFFSET;
				Assert.AreEqual(heights[i * POINTS + POINTS - 1], GetHeight(collider, inTile), HEIGHT_TOLERANCE, $"ray and vertex, {distance} m");
				Assert.AreEqual(GetHeight(collider, inTile), GetHeight(rightCollider, inNeighbour), HEIGHT_TOLERANCE, $"x border, {distance} m");
				Assert.AreEqual(GetHeight(collider, inTile.yx), GetHeight(forwardCollider, inNeighbour.yx), HEIGHT_TOLERANCE, $"z border, {distance} m");
			}

			collider.Dispose();
			rightCollider.Dispose();
			forwardCollider.Dispose();
		}

		private static void CheckMeshEdges(FloorTileBuild tile, FloorTileBuild right, FloorTileBuild forward)
		{
			const int POINTS = FloorTileBuildJob.GRAPHIC_POINTS;
			UnityEngine.Mesh mesh = tile.TakeMesh();
			UnityEngine.Mesh rightMesh = right.TakeMesh();
			UnityEngine.Mesh forwardMesh = forward.TakeMesh();
			Vector3[] vertices = mesh.vertices;
			Vector3[] normals = mesh.normals;
			Vector3[] rightVertices = rightMesh.vertices;
			Vector3[] rightNormals = rightMesh.normals;
			Vector3[] forwardVertices = forwardMesh.vertices;
			Vector3[] forwardNormals = forwardMesh.normals;

			for (int i = 0; i < POINTS; i++)
			{
				// Strictly equal, without any tolerance.
				int last = i * POINTS + POINTS - 1;
				Assert.IsTrue(vertices[last].y.Equals(rightVertices[i * POINTS].y), $"height, x border, vertex {i}");
				Assert.IsTrue(normals[last].Equals(rightNormals[i * POINTS]), $"normal, x border, vertex {i}");

				last = (POINTS - 1) * POINTS + i;
				Assert.IsTrue(vertices[last].y.Equals(forwardVertices[i].y), $"height, z border, vertex {i}");
				Assert.IsTrue(normals[last].Equals(forwardNormals[i]), $"normal, z border, vertex {i}");
			}

			Object.DestroyImmediate(mesh);
			Object.DestroyImmediate(rightMesh);
			Object.DestroyImmediate(forwardMesh);
		}

		/// <summary>
		/// Heights of the 257 x 257 vertices, read from what the collider stores: pairs of triangles, as quads whose diagonal
		/// goes from vertex 0 to vertex 2. Also checks that there is one pair per quad of the grid, with alternated diagonals.
		/// </summary>
		private static unsafe float[] GetColliderHeights(BlobAssetReference<Collider> collider)
		{
			const int POINTS = FloorTileBuildJob.COLLIDER_POINTS;
			const int QUADS = FloorTileBuildJob.COLLIDER_QUADS;
			LeafCollector collector = new LeafCollector { Quads = new NativeList<float3x4>(QUADS * QUADS * 2, Allocator.Temp) };
			((Unity.Physics.MeshCollider*)collider.GetUnsafePtr())->GetLeaves(ref collector);

			float[] heights = new float[POINTS * POINTS];
			bool[] isSet = new bool[QUADS * QUADS];

			for (int i = 0; i < collector.Quads.Length; i++)
			{
				float3x4 quad = collector.Quads[i];
				int2 min = new int2(POINTS, POINTS);
				int2 max = int2.zero;

				for (int j = 0; j < 4; j++)
				{
					int2 point = (int2)math.round(quad[j].xz / FloorTileBuildJob.COLLIDER_SPACING);
					heights[point.y * POINTS + point.x] = quad[j].y;
					min = math.min(min, point);
					max = math.max(max, point);
				}

				Assert.IsTrue(math.all(max - min == 1), $"a pair of triangles does not fit the quad {min}");
				isSet[min.y * QUADS + min.x] = true;

				float2 diagonal = quad[2].xz - quad[0].xz;
				Assert.AreEqual(((min.x + min.y) & 1) == 0, diagonal.x * diagonal.y > 0.0f, $"diagonal of the quad {min}");
			}
			CollectionAssert.DoesNotContain(isSet, false, "there are holes in the collider");
			return heights;
		}

		private static bool CastRay(BlobAssetReference<Collider> collider, float2 position, out RaycastHit hit)
		{
			RaycastInput input = new RaycastInput
			{
				Start = new float3(position.x, 1.0f, position.y),
				End = new float3(position.x, -1.0f, position.y),
				Filter = CollisionFilter.Default
			};
			return collider.Value.CastRay(input, out hit);
		}

		private static float GetHeight(BlobAssetReference<Collider> collider, float2 position)
		{
			Assert.IsTrue(CastRay(collider, position, out RaycastHit hit), $"hole in the collider at {position}");
			return hit.Position.y;
		}
		#endregion Internal Methods
		#endregion Methods

		private struct LeafCollector : ILeafColliderCollector
		{
			public NativeList<float3x4> Quads;

			public unsafe void AddLeaf(ColliderKey key, ref ChildCollider leaf)
			{
				PolygonCollider* polygon = (PolygonCollider*)leaf.Collider;
				Assert.IsTrue(polygon->IsQuad, "a triangle is not paired");
				Quads.Add(new float3x4(polygon->Vertices[0], polygon->Vertices[1], polygon->Vertices[2], polygon->Vertices[3]));
			}

			public void PushCompositeCollider(ColliderKeyPath compositeKey, MTransform parentFromComposite, out MTransform worldFromParent)
			{
				worldFromParent = parentFromComposite;
			}

			public void PopCompositeCollider(uint numCompositeKeyBits, MTransform worldFromParent) { }
		}

		/// <summary>
		/// A world with a floor and a vehicle, and only the streaming system.
		/// </summary>
		private sealed class TestFloor : IDisposable
		{
			private World _world = null;
			private Entity _vehicle = Entity.Null;

			public EntityManager Entities { get { return _world.EntityManager; } }

			public FloorTileStreamingSystem Streaming { get; private set; }

			public Entity Floor { get; private set; }

			public TestFloor()
			{
				_world = new World("InfiniteFloorTests");
				Streaming = _world.CreateSystemManaged<FloorTileStreamingSystem>();

				Floor = Entities.CreateEntity();
				Entities.AddComponentData(Floor, new FloorOrigin());
				Entities.AddComponentData(Floor, new InfiniteFloorSettings
				{
					Noise = NOISE,
					LoadRadius = LOAD_RADIUS,
					UnloadRadius = UNLOAD_RADIUS
				});

				// At the corner of four tiles.
				_vehicle = Entities.CreateEntity(typeof(ActiveVehicle), typeof(LocalTransform));
				MoveVehicle(new float2(1.0f, 1.0f));
			}

			public void MoveVehicle(float2 position)
			{
				Entities.SetComponentData(_vehicle, LocalTransform.FromPosition(position.x, 0.0f, position.y));
			}

			public void UpdateUntilBuilt()
			{
				Stopwatch watch = Stopwatch.StartNew();
				int previousCount = 0;

				do
				{
					Assert.Less(watch.ElapsedMilliseconds, BUILD_TIMEOUT_MS, "the tiles are not built");
					Thread.Sleep(1);
					previousCount = Streaming.TileCount;
					Streaming.Update();
				}
				while (Streaming.BuildCount > 0 || Streaming.TileCount != previousCount);
			}

			public List<int2> GetTiles()
			{
				List<int2> tiles = new List<int2>();
				using EntityQuery query = Entities.CreateEntityQuery(typeof(PhysicsCollider), typeof(LocalTransform));
				using NativeArray<LocalTransform> transforms = query.ToComponentDataArray<LocalTransform>(Allocator.Temp);

				for (int i = 0; i < transforms.Length; i++)
				{
					tiles.Add((int2)math.round(transforms[i].Position.xz / TILE_SIZE));
				}

				return tiles;
			}

			/// <summary>
			/// The tiles in the loading radius are there, and none in the unloading radius.
			/// </summary>
			public void CheckTiles(int2 center, int expectedCount)
			{
				List<int2> tiles = GetTiles();
				Assert.AreEqual(expectedCount, tiles.Count);
				int nearCount = 0;

				for (int i = 0; i < tiles.Count; i++)
				{
					int distance = math.cmax(math.abs(tiles[i] - center));
					Assert.Less(distance, UNLOAD_RADIUS);
					nearCount += distance <= LOAD_RADIUS ? 1 : 0;
				}

				Assert.AreEqual(LOADED_TILES, nearCount);
			}

			public void Dispose()
			{
				_world.Dispose();
			}
		}
	}
}
