namespace Eden.Floor
{
	using Unity.Entities;
	using Unity.Mathematics;
	using UnityEngine;

	/// <summary>
	/// Settings of the posts and reeds of the infinite floor. They exist as long as the entity that holds them.
	/// </summary>
	internal struct FloorPropSettings : IComponentData
	{
		public uint Seed;
		public int PostsPerTile;
		public float BreakSpeedRatio;
		public int ReedClumpsPerTile;
		public int ReedsPerClump;
		public float ReedFrequency;
		public float ReedDampingRatio;
		public UnityObjectRef<Mesh> Mesh;
		public UnityObjectRef<Material> PostMaterial;
		public UnityObjectRef<Material> ReedMaterial;
	}

	/// <summary>
	/// A post held by a joint, until a vehicle hits it fast enough. Disabled once it is broken.
	/// </summary>
	internal struct BreakablePost : IComponentData, IEnableableComponent
	{
		public Entity Joint;

		/// <summary>
		/// Part of the top speed of the vehicle from which the impact breaks the joint.
		/// </summary>
		public float BreakSpeedRatio;
	}

	/// <summary>
	/// A segment of a reed, held by a joint that bends and never breaks.
	/// </summary>
	internal struct ReedSegment : IComponentData { }

	/// <summary>
	/// Puts posts and reeds on the tiles of the infinite floor, with <see cref="FloorPropSpawnSystem"/>.
	/// The settings are read when the component is enabled.
	/// </summary>
	[DisallowMultipleComponent]
	internal sealed class FloorProps : MonoBehaviour
	{
		#region Fields
		#region Serialized
		[SerializeField] private uint _seed = 1u;
		[Tooltip("A cylinder of 1 m of diameter and 2 m of height, as the one of Unity.")]
		[SerializeField] private Mesh _mesh = null;

		[Header("Posts")]
		[SerializeField, Min(0)] private int _postsPerTile = 16;
		[Tooltip("The joint of a post breaks when it is hit at this part of the top speed of the vehicle.")]
		[SerializeField, Range(0.0f, 1.0f)] private float _breakSpeedRatio = 0.5f;
		[SerializeField] private Material _postMaterial = null;

		[Header("Reeds")]
		[SerializeField, Min(0)] private int _reedClumpsPerTile = 8;
		[SerializeField, Min(1)] private int _reedsPerClump = 5;
		[Tooltip("Stiffness of the joints, in Hz. The higher it is, the faster a reed straightens up.")]
		[SerializeField, Min(0.1f)] private float _reedFrequency = 6.0f;
		[Tooltip("Below 1, a reed swings before it stops.")]
		[SerializeField, Min(0.0f)] private float _reedDampingRatio = 1.0f;
		[SerializeField] private Material _reedMaterial = null;
		#endregion Serialized

		#region Internals
		private World _world = null;
		private Entity _entity = Entity.Null;
		#endregion Internals
		#endregion Fields

		#region Methods
		#region Monobehaviour Virtuals
		private void OnEnable()
		{
			World world = World.DefaultGameObjectInjectionWorld;

			if (world == null || world.IsCreated == false)
			{
				Debug.LogError("The floor props need a default world, and there is none.", this);
				return;
			}

			if (_mesh == null || _postMaterial == null || _reedMaterial == null)
			{
				Debug.LogError("The floor props miss a mesh or a material: they will collide, but not be visible.", this);
			}

			_world = world;
			_entity = world.EntityManager.CreateEntity();
			world.EntityManager.AddComponentData(_entity, new FloorPropSettings
			{
				Seed = _seed,
				PostsPerTile = _postsPerTile,
				BreakSpeedRatio = _breakSpeedRatio,
				ReedClumpsPerTile = _reedClumpsPerTile,
				ReedsPerClump = _reedsPerClump,
				ReedFrequency = _reedFrequency,
				ReedDampingRatio = _reedDampingRatio,
				Mesh = _mesh,
				PostMaterial = _postMaterial,
				ReedMaterial = _reedMaterial
			});
		}

		private void OnDisable()
		{
			// The world is destroyed first when leaving Play mode.
			if (_world != null && _world.IsCreated && _world.EntityManager.Exists(_entity))
			{
				_world.EntityManager.DestroyEntity(_entity);
			}

			_world = null;
			_entity = Entity.Null;
		}
		#endregion Monobehaviour Virtuals
		#endregion Methods
	}
}
