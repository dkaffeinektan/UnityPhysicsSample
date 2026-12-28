namespace Eden.Floor
{
	using Unity.Collections;
	using Unity.Entities;
	using Unity.Mathematics;
	using Unity.Physics;
	using Unity.Physics.GraphicsIntegration;
	using Unity.Physics.Systems;
	using Unity.Rendering;
	using Unity.Transforms;
	using UnityEngine;
	using UnityEngine.Rendering;
	using CapsuleCollider = Unity.Physics.CapsuleCollider;
	using Collider = Unity.Physics.Collider;
	using Material = UnityEngine.Material;
	using Random = Unity.Mathematics.Random;
	using RaycastHit = Unity.Physics.RaycastHit;

	/// <summary>
	/// Puts posts and reeds on each new tile of the infinite floor. The same tile always gets the same ones.
	/// They are in the LinkedEntityGroup of their tile with their joints, so they are destroyed with it, wherever they are.
	/// </summary>
	/// <remarks>
	/// They are not children of the tile, as a dynamic body cannot have a parent.
	/// SystemBase, as it puts a mesh and materials on the prefabs. They are in a RenderMeshArray, which the MouseHoverSystem of
	/// the samples needs on what the mouse points at.
	/// It runs without settings too, because the props have to be removed when the settings are.
	/// </remarks>
	[UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
	[UpdateAfter(typeof(FloorTileStreamingSystem))]
	[UpdateBefore(typeof(PhysicsSystemGroup))]
	internal sealed partial class FloorPropSpawnSystem : SystemBase
	{
		#region Fields
		public const int SEGMENTS_PER_REED = 3;
		public const float POST_HEIGHT = 1.2f;
		public const float SEGMENT_HEIGHT = 0.5f;

		// To apply to the inverse mass and inertia of a post once it is broken.
		public const float BROKEN_INVERSE_MASS_FACTOR = ANCHORED_POST_MASS / POST_MASS;

		private const float POST_RADIUS = 0.1f;
		private const float POST_MASS = 20.0f;

		// While its joint holds, a post is as heavy as a vehicle: the solver cannot hold a light body between two heavy ones.
		private const float ANCHORED_POST_MASS = 2000.0f;

		private const float SEGMENT_RADIUS = 0.025f;
		private const float SEGMENT_MASS = 0.3f;
		private const float REED_DRAG = 4.0f;
		private const float CLUMP_RADIUS = 0.8f;

		// Largest angles of the joint at the ground, and of the others, in degrees. There is no ground to stop a reed.
		private const float MAX_BASE_ANGLE = 80.0f;
		private const float MAX_ANGLE = 40.0f;

		// Distances from the border of the tile, from a post, and from the vehicle, in meters.
		private const float BORDER_DISTANCE = 2.0f;
		private const float POST_DISTANCE = 1.5f;
		private const float VEHICLE_DISTANCE = 8.0f;

		// Size of the cylinder of Unity.
		private const float MESH_RADIUS = 0.5f;
		private const float MESH_HEIGHT = 2.0f;

		private BlobAssetReference<Collider> _postCollider = default;
		private BlobAssetReference<Collider> _segmentCollider = default;
		private EntityArchetype _jointArchetype = default;
		private EntityQuery _newTiles = default;
		private EntityQuery _populatedTiles = default;

		private Entity _settingsEntity = Entity.Null;
		private FloorPropSettings _settings = default;
		private Entity _postPrefab = Entity.Null;
		private Entity _segmentPrefab = Entity.Null;
		#endregion Fields

		#region Methods
		#region System Virtuals
		protected override void OnCreate()
		{
			CylinderGeometry post = new CylinderGeometry
			{
				Orientation = quaternion.RotateX(math.PIHALF),
				Height = POST_HEIGHT,
				Radius = POST_RADIUS,
				BevelRadius = 0.01f,
				SideCount = 12
			};
			CapsuleGeometry segment = new CapsuleGeometry
			{
				Vertex0 = new float3(0.0f, SEGMENT_RADIUS - SEGMENT_HEIGHT * 0.5f, 0.0f),
				Vertex1 = new float3(0.0f, SEGMENT_HEIGHT * 0.5f - SEGMENT_RADIUS, 0.0f),
				Radius = SEGMENT_RADIUS
			};
			CollisionFilter reedFilter = CollisionFilter.Default;
			reedFilter.GroupIndex = FloorTileBuildJob.REED_GROUP;

			// The reeds have to slide along the vehicle, and not to hold it.
			Unity.Physics.Material reedMaterial = Unity.Physics.Material.Default;
			reedMaterial.Friction = 0.0f;
			reedMaterial.FrictionCombinePolicy = Unity.Physics.Material.CombinePolicy.Minimum;

			_postCollider = CylinderCollider.Create(post, CollisionFilter.Default);
			_segmentCollider = CapsuleCollider.Create(segment, reedFilter, reedMaterial);
			_jointArchetype = EntityManager.CreateArchetype(typeof(PhysicsConstrainedBodyPair), typeof(PhysicsJoint), typeof(PhysicsWorldIndex));

			_newTiles = SystemAPI.QueryBuilder().WithAll<FloorTileCoordinate, PhysicsCollider>().WithNone<LinkedEntityGroup>().Build();
			_populatedTiles = SystemAPI.QueryBuilder().WithAll<FloorTileCoordinate, LinkedEntityGroup>().Build();
		}

		protected override void OnUpdate()
		{
			UpdateSettings();

			if (_settingsEntity == Entity.Null || _newTiles.IsEmpty)
			{
				return;
			}

			using NativeArray<Entity> tiles = _newTiles.ToEntityArray(Allocator.Temp);

			for (int i = 0; i < tiles.Length; i++)
			{
				PopulateTile(tiles[i]);
			}
		}

		protected override void OnStopRunning()
		{
			RemoveProps();
		}

		protected override void OnDestroy()
		{
			// Nothing can query the physics world anymore.
			_postCollider.Dispose();
			_segmentCollider.Dispose();
		}
		#endregion System Virtuals

		#region Settings
		private void UpdateSettings()
		{
			SystemAPI.TryGetSingletonEntity<FloorPropSettings>(out Entity settingsEntity);

			if (settingsEntity == _settingsEntity)
			{
				return;
			}

			RemoveProps();

			if (settingsEntity == Entity.Null)
			{
				return;
			}

			_settingsEntity = settingsEntity;
			_settings = SystemAPI.GetComponent<FloorPropSettings>(settingsEntity);
			CreatePrefabs();
		}

		private void RemoveProps()
		{
			if (_settingsEntity == Entity.Null)
			{
				return;
			}

			using NativeArray<Entity> tiles = _populatedTiles.ToEntityArray(Allocator.Temp);

			for (int i = 0; i < tiles.Length; i++)
			{
				NativeArray<LinkedEntityGroup> group = EntityManager.GetBuffer<LinkedEntityGroup>(tiles[i]).ToNativeArray(Allocator.Temp);

				// The first one is the tile itself.
				EntityManager.RemoveComponent<LinkedEntityGroup>(tiles[i]);
				EntityManager.DestroyEntity(group.Reinterpret<Entity>().GetSubArray(1, group.Length - 1));
			}

			EntityManager.DestroyEntity(_postPrefab);
			EntityManager.DestroyEntity(_segmentPrefab);
			_postPrefab = Entity.Null;
			_segmentPrefab = Entity.Null;
			_settingsEntity = Entity.Null;
		}
		#endregion Settings

		#region Prefabs
		private void CreatePrefabs()
		{
			PhysicsMass postMass = PhysicsMass.CreateDynamic(_postCollider.Value.MassProperties, ANCHORED_POST_MASS);
			_postPrefab = CreatePrefab(_postCollider, postMass, POST_RADIUS, POST_HEIGHT, _settings.PostMaterial.Value);
			EntityManager.AddComponentData(_postPrefab, new BreakablePost { BreakSpeedRatio = _settings.BreakSpeedRatio });

			// A thin capsule has almost no inertia around its axis, which makes the joints unstable: it gets the same everywhere.
			PhysicsMass segmentMass = PhysicsMass.CreateDynamic(_segmentCollider.Value.MassProperties, SEGMENT_MASS);
			segmentMass.InverseInertia = math.cmin(segmentMass.InverseInertia);
			_segmentPrefab = CreatePrefab(_segmentCollider, segmentMass, SEGMENT_RADIUS, SEGMENT_HEIGHT, _settings.ReedMaterial.Value);
			EntityManager.AddComponent<ReedSegment>(_segmentPrefab);

			// The air slows down a body that light: without it, a reed swings for a long time.
			EntityManager.SetComponentData(_segmentPrefab, new PhysicsDamping { Linear = REED_DRAG, Angular = REED_DRAG });

			// Only the joints hold a reed, which would sag otherwise.
			EntityManager.AddComponentData(_segmentPrefab, new PhysicsGravityFactor { Value = 0.0f });
		}

		private Entity CreatePrefab(BlobAssetReference<Collider> collider, PhysicsMass mass, float radius, float height, Material material)
		{
			float3 scale = new float3(radius / MESH_RADIUS, height / MESH_HEIGHT, radius / MESH_RADIUS);
			Entity prefab = EntityManager.CreateEntity(typeof(Prefab), typeof(LocalToWorld), typeof(PhysicsVelocity));
			EntityManager.AddComponentData(prefab, LocalTransform.Identity);
			EntityManager.AddComponentData(prefab, new PostTransformMatrix { Value = float4x4.Scale(scale) });
			EntityManager.AddComponentData(prefab, new PhysicsCollider { Value = collider });
			EntityManager.AddComponentData(prefab, mass);
			EntityManager.AddComponentData(prefab, new PhysicsDamping { Linear = 0.1f, Angular = 0.3f });
			EntityManager.AddComponentData(prefab, new PhysicsGraphicalSmoothing { ApplySmoothing = 1 });
			EntityManager.AddSharedComponent(prefab, new PhysicsWorldIndex());

			Mesh mesh = _settings.Mesh.Value;

			if (mesh != null && material != null)
			{
				RenderMeshDescription description = new RenderMeshDescription(ShadowCastingMode.On, receiveShadows: true);
				RenderMeshArray graphics = new RenderMeshArray(new Material[] { material }, new Mesh[] { mesh });
				RenderMeshUtility.AddComponents(prefab, EntityManager, in description, graphics, MaterialMeshInfo.FromRenderMeshArrayIndices(0, 0));
			}

			return prefab;
		}
		#endregion Prefabs

		#region Tiles
		/// <summary>
		/// Structural changes are made directly, as the tile itself: the physics step that follows needs the props.
		/// </summary>
		private void PopulateTile(Entity tile)
		{
			int2 coordinate = EntityManager.GetComponentData<FloorTileCoordinate>(tile).Value;
			Random random = Random.CreateFromIndex(math.hash(new int3(coordinate, (int)_settings.Seed)));
			NativeList<float3> posts = new NativeList<float3>(_settings.PostsPerTile, Allocator.Temp);
			NativeList<float3> reeds = new NativeList<float3>(_settings.ReedClumpsPerTile * _settings.ReedsPerClump, Allocator.Temp);
			NativeList<Entity> props = new NativeList<Entity>(Allocator.Temp);
			props.Add(tile);

			// A tile whose build failed has no collider.
			if (EntityManager.GetComponentData<PhysicsCollider>(tile).IsValid)
			{
				ChoosePositions(tile, ref random, posts, reeds);
				CreatePosts(tile, posts, props);
				CreateReeds(tile, reeds, props);
			}

			// Added even if it is empty, as it also tells that the tile is populated.
			DynamicBuffer<LinkedEntityGroup> group = EntityManager.AddBuffer<LinkedEntityGroup>(tile);
			group.AddRange(props.AsArray().Reinterpret<LinkedEntityGroup>());
		}

		/// <summary>
		/// The positions are on the ground, in the space of the tile. The random draws do not depend on what is left out, so
		/// a vehicle only changes the props around it.
		/// </summary>
		private void ChoosePositions(Entity tile, ref Random random, NativeList<float3> posts, NativeList<float3> reeds)
		{
			const float MAX = FloorTileBuildJob.TILE_SIZE - BORDER_DISTANCE;
			PhysicsCollider ground = EntityManager.GetComponentData<PhysicsCollider>(tile);
			NativeList<float2> vehicles = GetVehiclePositions(EntityManager.GetComponentData<LocalTransform>(tile).Position.xz);

			for (int i = 0; i < _settings.PostsPerTile; i++)
			{
				TryAddPosition(random.NextFloat2(BORDER_DISTANCE, MAX), vehicles, in ground, posts, posts);
			}

			for (int i = 0; i < _settings.ReedClumpsPerTile; i++)
			{
				float2 center = random.NextFloat2(BORDER_DISTANCE + CLUMP_RADIUS, MAX - CLUMP_RADIUS);

				for (int j = 0; j < _settings.ReedsPerClump; j++)
				{
					float2 offset = random.NextFloat2Direction() * CLUMP_RADIUS * math.sqrt(random.NextFloat());
					TryAddPosition(center + offset, vehicles, in ground, posts, reeds);
				}
			}
		}

		private static void TryAddPosition(float2 position, NativeList<float2> vehicles, in PhysicsCollider ground,
			NativeList<float3> posts, NativeList<float3> positions)
		{
			for (int i = 0; i < vehicles.Length; i++)
			{
				if (math.distance(position, vehicles[i]) < VEHICLE_DISTANCE)
				{
					return;
				}
			}

			for (int i = 0; i < posts.Length; i++)
			{
				if (math.distance(position, posts[i].xz) < POST_DISTANCE)
				{
					return;
				}
			}

			RaycastInput ray = new RaycastInput
			{
				Start = new float3(position.x, 1000.0f, position.y),
				End = new float3(position.x, -1000.0f, position.y),
				Filter = CollisionFilter.Default
			};

			if (ground.Value.Value.CastRay(ray, out RaycastHit hit))
			{
				positions.Add(hit.Position);
			}
		}

		private NativeList<float2> GetVehiclePositions(float2 tilePosition)
		{
			NativeList<float2> positions = new NativeList<float2>(Allocator.Temp);

			foreach (RefRO<LocalTransform> transform in SystemAPI.Query<RefRO<LocalTransform>>().WithAny<Vehicle, ActiveVehicle>())
			{
				positions.Add(transform.ValueRO.Position.xz - tilePosition);
			}

			return positions;
		}

		private void CreatePosts(Entity tile, NativeList<float3> positions, NativeList<Entity> props)
		{
			float3 origin = EntityManager.GetComponentData<LocalTransform>(tile).Position;
			float3 halfHeight = new float3(0.0f, POST_HEIGHT * 0.5f, 0.0f);
			NativeArray<Entity> posts = EntityManager.Instantiate(_postPrefab, positions.Length, Allocator.Temp);
			NativeArray<Entity> joints = EntityManager.CreateEntity(_jointArchetype, positions.Length, Allocator.Temp);

			for (int i = 0; i < posts.Length; i++)
			{
				PhysicsJoint joint = PhysicsJoint.CreateFixed(GetFrame(-halfHeight), GetFrame(positions[i]));
				SetJoint(joints[i], posts[i], tile, in joint);
				EntityManager.SetComponentData(posts[i], LocalTransform.FromPosition(origin + positions[i] + halfHeight));

				BreakablePost post = EntityManager.GetComponentData<BreakablePost>(posts[i]);
				post.Joint = joints[i];
				EntityManager.SetComponentData(posts[i], post);
			}

			props.AddRange(posts);
			props.AddRange(joints);
		}

		private void CreateReeds(Entity tile, NativeList<float3> positions, NativeList<Entity> props)
		{
			float3 origin = EntityManager.GetComponentData<LocalTransform>(tile).Position;
			float3 height = new float3(0.0f, SEGMENT_HEIGHT, 0.0f);
			float3 halfHeight = height * 0.5f;
			int count = positions.Length * SEGMENTS_PER_REED;
			NativeArray<Entity> segments = EntityManager.Instantiate(_segmentPrefab, count, Allocator.Temp);
			NativeArray<Entity> joints = EntityManager.CreateEntity(_jointArchetype, count, Allocator.Temp);

			FixedList512Bytes<Constraint> baseConstraints = GetReedConstraints(MAX_BASE_ANGLE);
			FixedList512Bytes<Constraint> constraints = GetReedConstraints(MAX_ANGLE);

			for (int i = 0; i < count; i++)
			{
				int level = i % SEGMENTS_PER_REED;
				float3 position = positions[i / SEGMENTS_PER_REED];
				Entity support = level == 0 ? tile : segments[i - 1];
				PhysicsJoint joint = PhysicsJoint.CreateFixed(GetFrame(-halfHeight), GetFrame(level == 0 ? position : halfHeight));
				joint.SetConstraints(level == 0 ? baseConstraints : constraints);
				SetJoint(joints[i], segments[i], support, in joint);
				EntityManager.SetComponentData(segments[i], LocalTransform.FromPosition(origin + position + halfHeight + height * level));
			}

			props.AddRange(segments);
			props.AddRange(joints);
		}

		/// <summary>
		/// A soft angular constraint bends the reed and straightens it up, and a stiff one limits its angle.
		/// </summary>
		private FixedList512Bytes<Constraint> GetReedConstraints(float maxAngle)
		{
			const int REED_AXIS = 1;
			FixedList512Bytes<Constraint> constraints = new FixedList512Bytes<Constraint>();
			constraints.Add(Constraint.BallAndSocket());
			constraints.Add(Constraint.FixedAngle(_settings.ReedFrequency, _settings.ReedDampingRatio));
			constraints.Add(Constraint.Cone(REED_AXIS, new Unity.Physics.Math.FloatRange(0.0f, math.radians(maxAngle))));
			return constraints;
		}

		private void SetJoint(Entity entity, Entity body, Entity support, in PhysicsJoint joint)
		{
			EntityManager.SetComponentData(entity, new PhysicsConstrainedBodyPair(body, support, false));
			EntityManager.SetComponentData(entity, joint);
		}

		private static BodyFrame GetFrame(float3 position)
		{
			return new BodyFrame(new RigidTransform(quaternion.identity, position));
		}
		#endregion Tiles
		#endregion Methods
	}
}
