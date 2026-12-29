namespace Eden.Floor
{
	using Unity.Entities;
	using Unity.Mathematics;
	using UnityEngine;

	/// <summary>
	/// Settings of the infinite floor. The floor exists as long as the entity that holds them.
	/// </summary>
	internal struct InfiniteFloorSettings : IComponentData
	{
		public FloorNoise Noise;
		public int LoadRadius;
		public int UnloadRadius;
		public int OriginShiftDistance;
		public UnityObjectRef<Material> Material;
	}

	/// <summary>
	/// Puts an infinite floor in the scene, streamed around the active vehicle by <see cref="FloorTileStreamingSystem"/>.
	/// The settings are read when the component is enabled.
	/// </summary>
	[DisallowMultipleComponent]
	internal sealed class InfiniteFloor : MonoBehaviour
	{
		#region Fields
		#region Serialized
		[Header("Surface")]
		[SerializeField] private uint _seed = 1u;
		[Tooltip("The height stays between minus and plus this value, in meters.")]
		[SerializeField, Min(0.0f)] private float _amplitude = 0.1f;
		[Tooltip("Distance at which the correlation between two heights falls to 1/e, in meters. Independent of the tiles.")]
		[SerializeField, Min(1.0f)] private float _characteristicDistance = 64.0f;
		[Tooltip("Its shader is expected to be Eden/Infinite Floor.")]
		[SerializeField] private Material _material = null;

		[Header("Streaming")]
		[Tooltip("Tiles up to this distance from the vehicle's tile are loaded, in tiles.")]
		[SerializeField, Min(1)] private int _loadRadius = 1;
		[Tooltip("Tiles from this distance to the vehicle's tile are unloaded, in tiles.")]
		[SerializeField, Min(2)] private int _unloadRadius = 3;
		[Tooltip("When the vehicle is this far from the origin of the world, everything is moved back to it, in tiles.")]
		[SerializeField, Min(1)] private int _originShiftDistance = 8;
		#endregion Serialized

		#region Internals
		private World _world = null;
		private Entity _entity = Entity.Null;

		// Kept while the component is disabled, as the world stays shifted.
		private FloorOrigin _origin = default;
		#endregion Internals
		#endregion Fields

		#region Methods
		#region Monobehaviour Virtuals
		private void OnValidate()
		{
			// A tile must not be loaded and unloaded at the same distance.
			_unloadRadius = math.max(_unloadRadius, _loadRadius + 1);
		}

		private void OnEnable()
		{
			World world = World.DefaultGameObjectInjectionWorld;

			if (world == null || world.IsCreated == false)
			{
				Debug.LogError("The infinite floor needs a default world, and there is none.", this);
				return;
			}

			if (_material == null)
			{
				Debug.LogError("The infinite floor has no material: it will collide, but not be visible.", this);
			}

			InfiniteFloorSettings settings = new InfiniteFloorSettings
			{
				Noise = new FloorNoise
				{
					Seed = _seed,
					Amplitude = _amplitude,
					CharacteristicDistance = _characteristicDistance
				},
				LoadRadius = _loadRadius,
				UnloadRadius = _unloadRadius,
				OriginShiftDistance = _originShiftDistance,
				Material = _material
			};

			_world = world;
			_entity = world.EntityManager.CreateEntity();
			world.EntityManager.AddComponentData(_entity, settings);
			world.EntityManager.AddComponentData(_entity, _origin);
		}

		private void OnDisable()
		{
			// The world is destroyed first when leaving Play mode.
			if (_world != null && _world.IsCreated && _world.EntityManager.Exists(_entity))
			{
				_origin = _world.EntityManager.GetComponentData<FloorOrigin>(_entity);
				_world.EntityManager.DestroyEntity(_entity);
			}

			_world = null;
			_entity = Entity.Null;
		}

		private void OnDestroy()
		{
			OriginShiftRegistry.ResetOrigin();
		}
		#endregion Monobehaviour Virtuals
		#endregion Methods
	}
}
