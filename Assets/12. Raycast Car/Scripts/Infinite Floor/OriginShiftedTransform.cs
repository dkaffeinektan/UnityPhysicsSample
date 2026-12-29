namespace Eden.Floor
{
	using System.Collections.Generic;
	using Unity.Mathematics;
	using UnityEngine;

	/// <summary>
	/// Moves a GameObject with the origin of the world. To put on the root of a hierarchy: its children follow, and the
	/// rigidbodies among them keep their exact position and velocity.
	/// </summary>
	/// <remarks>
	/// While disabled, the object is left where it is, and catches up when it is enabled again: its position must not be set
	/// again in between, as a pool would do. Not for static objects, nor for those that copy the position of an entity.
	/// Particles, trails and lines in world space are not moved.
	/// </remarks>
	[DisallowMultipleComponent]
	internal sealed class OriginShiftedTransform : MonoBehaviour, IOriginShiftable
	{
		#region Fields
		// Shared, as shifts happen on the main thread only.
		private static readonly List<Rigidbody> BODIES = new List<Rigidbody>();
		private static readonly List<Pose> BODY_POSES = new List<Pose>();

		[Tooltip("On when the position was set in a scene, before any shift. Off for a prefab instantiated at a position of the "
			+ "current world, for example near the vehicle. Such a prefab has to be instantiated active.")]
		[SerializeField] private bool _isScenePosition = true;

		// The one for which the position is valid.
		private FloorOrigin _origin = default;
		#endregion Fields

		#region Methods
		#region Monobehaviour Virtuals
		private void Awake()
		{
			if (_isScenePosition == false)
			{
				_origin = OriginShiftRegistry.Origin;
			}
		}

		private void OnEnable()
		{
			Transform parent = transform.parent;

			if (parent != null && parent.GetComponentInParent<OriginShiftedTransform>(true) != null)
			{
				Debug.LogError("A parent is already moved with the origin of the world: this component is ignored.", this);
				return;
			}

			FloorOrigin origin = OriginShiftRegistry.Origin;

			if (math.any(origin.Tile != _origin.Tile))
			{
				OnOriginShift(origin.GetPosition(_origin.Tile));
			}

			OriginShiftRegistry.Register(this);
		}

		private void OnDisable()
		{
			OriginShiftRegistry.Unregister(this);
		}
		#endregion Monobehaviour Virtuals

		public void OnOriginShift(float3 offset)
		{
			_origin = OriginShiftRegistry.Origin;

			// The transform of an interpolated body is late compared with the body: each one is moved from its own pose.
			GetComponentsInChildren(true, BODIES);
			int bodyCount = BODIES.Count;

			for (int i = 0; i < bodyCount; i++)
			{
				BODY_POSES.Add(new Pose(BODIES[i].position + (Vector3)offset, BODIES[i].rotation));
			}

			transform.position += (Vector3)offset;

			if (bodyCount > 0)
			{
				// Gives the late poses to the bodies now, or it would be done after the right ones are set.
				Physics.SyncTransforms();
			}

			for (int i = 0; i < bodyCount; i++)
			{
				BODIES[i].position = BODY_POSES[i].position;
				BODIES[i].rotation = BODY_POSES[i].rotation;
			}

			BODIES.Clear();
			BODY_POSES.Clear();
		}
		#endregion Methods
	}
}
