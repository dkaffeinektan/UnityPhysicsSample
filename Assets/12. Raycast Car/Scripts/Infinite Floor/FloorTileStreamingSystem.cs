namespace Eden.Floor
{
	using System.Collections.Generic;
	using Unity.Collections;
	using Unity.Entities;
	using Unity.Jobs;
	using Unity.Mathematics;
	using Unity.Physics;
	using Unity.Physics.Systems;
	using Unity.Rendering;
	using Unity.Transforms;
	using UnityEngine;
	using UnityEngine.Rendering;
	using Collider = Unity.Physics.Collider;
	using Material = UnityEngine.Material;

	/// <summary>
	/// Loads the tiles of the infinite floor around the active vehicle, and unloads the distant ones.
	/// It owns everything it loads: entities, meshes and colliders are released when a tile is unloaded, when the floor
	/// is removed, and when the system stops or its world is destroyed.
	/// </summary>
	/// <remarks>
	/// SystemBase, as it creates meshes and registers them with the managed EntitiesGraphicsSystem.
	/// It runs without a floor too, because the tiles of a floor that was just removed have to be released.
	/// </remarks>
	[UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
	[UpdateBefore(typeof(PhysicsSystemGroup))]
	internal sealed partial class FloorTileStreamingSystem : SystemBase
	{
		#region Fields
		// Physics jobs share the workers with the builds, which must not take all of them.
		private const int MAX_BACKGROUND_BUILDS = 2;

		// The simulation waits for the tiles closer than this to the vehicle, in meters. It covers its wheels.
		private const float REQUIRED_DISTANCE = 8.0f;

		private const int INITIAL_CAPACITY = 64;

		private readonly List<FloorTile> _tiles = new List<FloorTile>(INITIAL_CAPACITY);
		private readonly List<FloorTileBuild> _builds = new List<FloorTileBuild>(INITIAL_CAPACITY);

		// The last built physics world still points to the colliders of the tiles that were just unloaded, and it can be
		// queried until the next one is built. A collider goes through both lists, so a build always happens in between.
		private NativeList<BlobAssetReference<Collider>> _retiredColliders = default;
		private NativeList<BlobAssetReference<Collider>> _freeableColliders = default;

		private Entity _floor = Entity.Null;
		private InfiniteFloorSettings _settings = default;
		private BatchMaterialID _materialID = BatchMaterialID.Null;
		#endregion Fields

		#region Properties
		public int TileCount { get { return _tiles.Count; } }

		public int BuildCount { get { return _builds.Count; } }

		public int PendingColliderCount { get { return _retiredColliders.Length + _freeableColliders.Length; } }
		#endregion Properties

		#region Methods
		#region System Virtuals
		protected override void OnCreate()
		{
			_retiredColliders = new NativeList<BlobAssetReference<Collider>>(INITIAL_CAPACITY, Allocator.Persistent);
			_freeableColliders = new NativeList<BlobAssetReference<Collider>>(INITIAL_CAPACITY, Allocator.Persistent);
		}

		protected override void OnUpdate()
		{
			FreeRetiredColliders();
			UpdateFloor();

			if (_floor == Entity.Null || TryGetVehiclePosition(out float3 position) == false)
			{
				return;
			}

			int2 center = GetTileCoordinate(position.xz);
			int2 requiredMin = GetTileCoordinate(position.xz - REQUIRED_DISTANCE);
			int2 requiredMax = GetTileCoordinate(position.xz + REQUIRED_DISTANCE);

			UnloadDistantTiles(center);
			StartBuilds(center, requiredMin, requiredMax);
			FinishBuilds(center, requiredMin, requiredMax);
		}

		protected override void OnStopRunning()
		{
			// When a world is destroyed, this is called while all its systems still exist: the graphics can be released.
			RemoveFloor();
		}

		protected override void OnDestroy()
		{
			// Nothing can query the physics world anymore.
			FreeColliders(_retiredColliders);
			FreeColliders(_freeableColliders);
			_retiredColliders.Dispose();
			_freeableColliders.Dispose();
		}
		#endregion System Virtuals

		#region Floor
		private void UpdateFloor()
		{
			SystemAPI.TryGetSingletonEntity<InfiniteFloorSettings>(out Entity floor);

			if (floor == _floor)
			{
				return;
			}

			RemoveFloor();

			if (floor == Entity.Null)
			{
				return;
			}

			_floor = floor;
			_settings = SystemAPI.GetComponent<InfiniteFloorSettings>(floor);

			EntitiesGraphicsSystem graphics = World.GetExistingSystemManaged<EntitiesGraphicsSystem>();
			Material material = _settings.Material.Value;

			if (graphics != null && material != null)
			{
				_materialID = graphics.RegisterMaterial(material);
			}
		}

		private void RemoveFloor()
		{
			for (int i = _builds.Count - 1; i >= 0; i--)
			{
				_builds[i].Dispose();
			}

			_builds.Clear();

			for (int i = _tiles.Count - 1; i >= 0; i--)
			{
				UnloadTile(i);
			}

			if (_materialID != BatchMaterialID.Null)
			{
				World.GetExistingSystemManaged<EntitiesGraphicsSystem>().UnregisterMaterial(_materialID);
				_materialID = BatchMaterialID.Null;
			}

			_floor = Entity.Null;
		}

		private bool TryGetVehiclePosition(out float3 position)
		{
			foreach (RefRO<LocalTransform> transform in SystemAPI.Query<RefRO<LocalTransform>>().WithAll<ActiveVehicle>())
			{
				position = transform.ValueRO.Position;
				return true;
			}

			position = float3.zero;
			return false;
		}
		#endregion Floor

		#region Builds
		private void StartBuilds(int2 center, int2 requiredMin, int2 requiredMax)
		{
			int previousCount = _builds.Count;

			for (int z = requiredMin.y; z <= requiredMax.y; z++)
			{
				for (int x = requiredMin.x; x <= requiredMax.x; x++)
				{
					TryStartBuild(new int2(x, z));
				}
			}

			int radius = _settings.LoadRadius;

			for (int z = -radius; z <= radius; z++)
			{
				for (int x = -radius; x <= radius && _builds.Count < MAX_BACKGROUND_BUILDS; x++)
				{
					TryStartBuild(center + new int2(x, z));
				}
			}

			if (_builds.Count != previousCount)
			{
				JobHandle.ScheduleBatchedJobs();
			}
		}

		private void TryStartBuild(int2 coordinate)
		{
			if (HasTile(coordinate) == false)
			{
				_builds.Add(new FloorTileBuild(in _settings.Noise, coordinate));
			}
		}

		private void FinishBuilds(int2 center, int2 requiredMin, int2 requiredMax)
		{
			for (int i = _builds.Count - 1; i >= 0; i--)
			{
				FloorTileBuild build = _builds[i];
				int2 coordinate = build.Coordinate;
				bool isRequired = math.all(coordinate >= requiredMin & coordinate <= requiredMax);

				if (isRequired == false && build.IsFinished == false)
				{
					continue;
				}

				// The vehicle may have gone away in the meantime.
				if (IsDistant(coordinate, center) == false)
				{
					LoadTile(build);
				}

				build.Dispose();
				_builds.RemoveAt(i);
			}
		}

		private bool HasTile(int2 coordinate)
		{
			int tileCount = _tiles.Count;
			for (int i = 0; i < tileCount; i++)
			{
				if (math.all(_tiles[i].Coordinate == coordinate))
				{
					return true;
				}
			}

			int buildCount = _builds.Count;
			for (int i = 0; i < buildCount; i++)
			{
				if (math.all(_builds[i].Coordinate == coordinate))
				{
					return true;
				}
			}

			return false;
		}
		#endregion Builds

		#region Tiles
		private static int2 GetTileCoordinate(float2 position)
		{
			return (int2)math.floor(position / FloorTileBuildJob.TILE_SIZE);
		}

		private bool IsDistant(int2 coordinate, int2 center)
		{
			return math.cmax(math.abs(coordinate - center)) >= _settings.UnloadRadius;
		}

		/// <summary>
		/// Structural changes are made directly rather than through a command buffer: the physics step that follows needs
		/// the tile, and only a few tiles are loaded each time the vehicle crosses a border.
		/// </summary>
		private void LoadTile(FloorTileBuild build)
		{
			float2 origin = (float2)build.Coordinate * FloorTileBuildJob.TILE_SIZE;
			LocalTransform transform = LocalTransform.FromPosition(origin.x, 0.0f, origin.y);

			FloorTile tile = new FloorTile
			{
				Coordinate = build.Coordinate,
				Entity = EntityManager.CreateEntity(),
				Collider = build.TakeCollider()
			};

			// Tracked before the rest, so it is released even if what follows fails.
			_tiles.Add(tile);

			EntityManager.AddComponentData(tile.Entity, transform);
			EntityManager.AddComponentData(tile.Entity, new LocalToWorld { Value = transform.ToMatrix() });
			EntityManager.AddComponentData(tile.Entity, new PhysicsCollider { Value = tile.Collider });
			EntityManager.AddSharedComponent(tile.Entity, new PhysicsWorldIndex());

			if (_materialID != BatchMaterialID.Null)
			{
				AddGraphics(tile, build.TakeMesh());
			}
		}

		private void AddGraphics(FloorTile tile, Mesh mesh)
		{
			tile.Mesh = mesh;
			tile.MeshID = World.GetExistingSystemManaged<EntitiesGraphicsSystem>().RegisterMesh(mesh);

			RenderMeshDescription description = new RenderMeshDescription(ShadowCastingMode.Off, receiveShadows: true);
			MaterialMeshInfo materialMeshInfo = new MaterialMeshInfo(_materialID, tile.MeshID);
			RenderMeshUtility.AddComponents(tile.Entity, EntityManager, in description, materialMeshInfo);
		}

		private void UnloadDistantTiles(int2 center)
		{
			for (int i = _tiles.Count - 1; i >= 0; i--)
			{
				if (IsDistant(_tiles[i].Coordinate, center))
				{
					UnloadTile(i);
				}
			}
		}

		private void UnloadTile(int index)
		{
			FloorTile tile = _tiles[index];
			_tiles.RemoveAt(index);

			EntityManager.DestroyEntity(tile.Entity);
			_retiredColliders.Add(tile.Collider);

			if (tile.Mesh != null)
			{
				World.GetExistingSystemManaged<EntitiesGraphicsSystem>().UnregisterMesh(tile.MeshID);

				// Destroy is delayed to the end of the frame, which does not come when leaving Play mode.
				Object.DestroyImmediate(tile.Mesh);
			}
		}

		private void FreeRetiredColliders()
		{
			if (PendingColliderCount == 0)
			{
				return;
			}

			// Jobs of the previous step may still be reading the physics world.
			EntityManager.CompleteDependencyBeforeRW<PhysicsWorldSingleton>();
			FreeColliders(_freeableColliders);
			_freeableColliders.AddRange(_retiredColliders.AsArray());
			_retiredColliders.Clear();
		}

		private static void FreeColliders(NativeList<BlobAssetReference<Collider>> colliders)
		{
			for (int i = 0; i < colliders.Length; i++)
			{
				// A build that failed leaves no collider, and must not prevent the others from being freed.
				if (colliders[i].IsCreated)
				{
					colliders[i].Dispose();
				}
			}

			colliders.Clear();
		}
		#endregion Tiles
		#endregion Methods

		/// <summary>
		/// A loaded tile, and what has to be released with it.
		/// </summary>
		private sealed class FloorTile
		{
			public int2 Coordinate = int2.zero;
			public Entity Entity = Entity.Null;
			public BlobAssetReference<Collider> Collider = default;
			public Mesh Mesh = null;
			public BatchMeshID MeshID = BatchMeshID.Null;
		}
	}
}
