namespace Eden.Floor
{
	using System.Collections.Generic;
	using Unity.Mathematics;
	using UnityEngine;

	/// <summary>
	/// Something outside of the entities that stores world positions, and moves them when the origin of the world moves.
	/// </summary>
	internal interface IOriginShiftable
	{
		/// <summary>
		/// Adds the offset to each stored world position. <see cref="OriginShiftRegistry.Origin"/> is already the new one.
		/// Nothing can be registered or unregistered from here.
		/// </summary>
		void OnOriginShift(float3 offset);
	}

	/// <summary>
	/// What <see cref="FloorOriginShiftSystem"/> moves in addition to the entities. Main thread only.
	/// </summary>
	/// <remarks>
	/// What copies the position of an entity must not be registered: it would move twice.
	/// </remarks>
	internal static class OriginShiftRegistry
	{
		#region Fields
		private const int INITIAL_CAPACITY = 64;

		private static readonly List<IOriginShiftable> SHIFTABLES = new List<IOriginShiftable>(INITIAL_CAPACITY);
		#endregion Fields

		#region Properties
		/// <summary>
		/// The current origin, for what was not registered during the previous shifts. It stays while the floor is disabled.
		/// </summary>
		public static FloorOrigin Origin { get; private set; }
		#endregion Properties

		#region Methods
		public static void Register(IOriginShiftable shiftable) { SHIFTABLES.Add(shiftable); }

		public static void Unregister(IOriginShiftable shiftable) { SHIFTABLES.Remove(shiftable); }

		public static void Shift(FloorOrigin origin, float3 offset)
		{
			Origin = origin;
			int count = SHIFTABLES.Count;

			for (int i = 0; i < count; i++)
			{
				SHIFTABLES[i].OnOriginShift(offset);
			}
		}

		/// <summary>
		/// The next floor starts at the first tile, and so does the content of its scene. What outlives the previous floor is
		/// moved back there.
		/// </summary>
		public static void ResetOrigin()
		{
			FloorOrigin origin = default;
			Shift(origin, origin.GetPosition(Origin.Tile));
		}

		// Statics outlive Play mode when the domain is not reloaded.
		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void Clear()
		{
			SHIFTABLES.Clear();
			Origin = default;
		}
		#endregion Methods
	}
}
