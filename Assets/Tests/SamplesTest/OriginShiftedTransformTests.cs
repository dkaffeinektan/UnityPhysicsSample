namespace Eden.Floor.Tests
{
	using System.Collections;
	using System.Collections.Generic;
	using System.Text.RegularExpressions;
	using NUnit.Framework;
	using Unity.Mathematics;
	using UnityEngine;
	using UnityEngine.TestTools;

	/// <summary>
	/// Checks that GameObjects follow the origin of the world, whether they are enabled during a shift or not.
	/// </summary>
	[TestFixture]
	internal sealed class OriginShiftedTransformTests
	{
		#region Fields
		private const float TILE_SIZE = FloorTileBuildJob.TILE_SIZE;
		private const float MAX_ANGLE = 0.1f;

		private static readonly Vector3 POSITION = new Vector3(1025.3f, 1.0f, -70.7f);

		private readonly List<GameObject> _objects = new List<GameObject>();
		#endregion Fields

		#region Methods
		[TearDown]
		public void DestroyObjects()
		{
			for (int i = 0; i < _objects.Count; i++)
			{
				Object.DestroyImmediate(_objects[i]);
			}

			_objects.Clear();
			OriginShiftRegistry.ResetOrigin();
		}

		[Test]
		public void Shift_MovesTheRootAndItsChildrenOnce()
		{
			Transform root = Create("Root", true).transform;
			Transform child = new GameObject("Child").transform;
			child.SetParent(root, false);
			child.localPosition = Vector3.up;

			Shift(new int2(8, -1));
			Assert.AreEqual(Expected(new int2(8, -1)), (float3)root.position);
			Assert.AreEqual(Vector3.up, child.localPosition);
		}

		[Test]
		public void Enable_CatchesUpWithTheMissedShifts()
		{
			GameObject target = Create("Target", true);
			Shift(new int2(8, 0));
			target.SetActive(false);
			Shift(new int2(16, 0));
			Shift(new int2(16, -8));
			Assert.AreEqual(Expected(new int2(8, 0)), (float3)target.transform.position, "moved while disabled");

			target.SetActive(true);
			Assert.AreEqual(Expected(new int2(16, -8)), (float3)target.transform.position);

			// Nothing was missed this time.
			target.SetActive(false);
			target.SetActive(true);
			Assert.AreEqual(Expected(new int2(16, -8)), (float3)target.transform.position);
		}

		/// <summary>
		/// When the component is enabled, the bodies may not be in the physics scene yet, or not at all for inactive children.
		/// </summary>
		[UnityTest]
		public IEnumerator Enable_CatchesUpWithItsRigidbodies([Values] bool isBodyFirst, [Values] bool isShiftedOnce)
		{
			GameObject target = new GameObject("Target");
			_objects.Add(target);
			target.SetActive(false);
			target.transform.position = POSITION;
			Rigidbody body = isBodyFirst ? target.AddComponent<Rigidbody>() : null;
			target.AddComponent<OriginShiftedTransform>();
			body = isBodyFirst ? body : target.AddComponent<Rigidbody>();
			body.useGravity = false;

			GameObject child = new GameObject("Inactive child");
			child.SetActive(false);
			child.transform.SetParent(target.transform, false);
			child.transform.localPosition = Vector3.up * 5.0f;
			Rigidbody childBody = child.AddComponent<Rigidbody>();
			childBody.useGravity = false;

			if (isShiftedOnce)
			{
				// Already used once: the bodies exist, but were taken out of the physics scene.
				target.SetActive(true);
				yield return new WaitForFixedUpdate();
				target.SetActive(false);
			}

			int2 tile = new int2(8, -1);
			Shift(tile);
			target.SetActive(true);
			child.SetActive(true);

			for (int i = 0; i < 3; i++)
			{
				Assert.Less(math.distance(Expected(tile), body.position), 0.001f, $"body, step {i}");
				Assert.Less(math.distance(Expected(tile), target.transform.position), 0.001f, $"transform, step {i}");
				Assert.Less(math.distance(Expected(tile) + math.up() * 5.0f, childBody.position), 0.001f, $"child body, step {i}");
				yield return new WaitForFixedUpdate();
			}
		}

		[Test]
		public void Create_AfterAShift_MovesOnlyScenePositions()
		{
			int2 tile = new int2(8, -1);
			Shift(tile);
			Transform fromScene = Create("From a scene", true).transform;
			Transform instantiated = Create("Instantiated", false).transform;
			Assert.AreEqual(Expected(tile), (float3)fromScene.position);
			Assert.AreEqual(POSITION, instantiated.position);

			// Both follow the next ones.
			Shift(new int2(9, -1));
			Assert.AreEqual(Expected(new int2(9, -1)), (float3)fromScene.position);
			Assert.AreEqual(POSITION - new Vector3(TILE_SIZE, 0.0f, 0.0f), instantiated.position);
		}

		[Test]
		public void Floor_ResetsTheOriginWhenDestroyedOnly()
		{
			LogAssert.Expect(LogType.Error, new Regex("no material"));
			GameObject floorObject = new GameObject("Floor");
			_objects.Add(floorObject);
			InfiniteFloor floor = floorObject.AddComponent<InfiniteFloor>();
			int2 tile = new int2(8, 0);
			Shift(tile);

			floor.enabled = false;
			Assert.AreEqual(tile, OriginShiftRegistry.Origin.Tile);
			Object.DestroyImmediate(floorObject);
			Assert.AreEqual(int2.zero, OriginShiftRegistry.Origin.Tile);
		}

		[Test]
		public void Reset_MovesWhatOutlivesTheFloor()
		{
			Transform target = Create("Target", true).transform;
			Shift(new int2(8, -1));
			OriginShiftRegistry.ResetOrigin();
			Assert.AreEqual((float3)POSITION, (float3)target.position);
			Shift(new int2(9, 0));
			Assert.AreEqual(Expected(new int2(9, 0)), (float3)target.position);
		}

		[Test]
		public void Shift_IgnoresAComponentUnderAnother()
		{
			Transform root = Create("Root", true).transform;
			GameObject child = new GameObject("Child");
			child.transform.SetParent(root, false);
			LogAssert.Expect(LogType.Error, new Regex("already moved"));
			child.AddComponent<OriginShiftedTransform>();
			Shift(new int2(8, -1));
			Assert.AreEqual(Expected(new int2(8, -1)), (float3)child.transform.position);
		}

		/// <summary>
		/// Two pairs of bodies move side by side, and only one pair is shifted. The bodies and what is drawn have to stay
		/// together: the transform of a body with interpolation is up to one step late, which is more than a meter here.
		/// </summary>
		[UnityTest]
		public IEnumerator Shift_KeepsTheMotionOfRigidbodies(
			[Values(RigidbodyInterpolation.None, RigidbodyInterpolation.Interpolate)] RigidbodyInterpolation interpolation)
		{
			const float DURATION = 1.0f;
			const int SHIFT_PERIOD = 7;
			const float TOLERANCE = 0.002f;
			Rigidbody[] shifted = CreateBodies(interpolation, 0.0f);
			Rigidbody[] reference = CreateBodies(interpolation, 50.0f);
			shifted[0].gameObject.AddComponent<OriginShiftedTransform>();
			Vector3 separation = new Vector3(0.0f, 0.0f, 50.0f);
			int2 tile = int2.zero;
			float endTime = Time.fixedTime + DURATION;

			for (int frame = 0; Time.fixedTime < endTime; frame++)
			{
				yield return null;

				if (frame % SHIFT_PERIOD == SHIFT_PERIOD - 1)
				{
					// Back and forth, to stay where floats are precise.
					tile.x = 8 - tile.x;
					Shift(tile);
				}

				// Seen by the scripts now, then once it is drawn.
				CheckBodies(shifted, reference, separation, tile, TOLERANCE, frame);
				yield return new WaitForEndOfFrame();
				CheckBodies(shifted, reference, separation, tile, TOLERANCE, frame);
			}

			Assert.Greater(reference[0].position.x - POSITION.x, 50.0f, "the bodies do not move");
		}

		#region Internal Methods
		private static void Shift(int2 tile)
		{
			FloorOrigin origin = new FloorOrigin { Tile = tile };
			OriginShiftRegistry.Shift(origin, origin.GetPosition(OriginShiftRegistry.Origin.Tile));
		}

		private static float3 Expected(int2 tile)
		{
			return (float3)POSITION - new float3(tile.x, 0.0f, tile.y) * TILE_SIZE;
		}

		private static void CheckBodies(Rigidbody[] shifted, Rigidbody[] reference, Vector3 separation, int2 tile, float tolerance, int frame)
		{
			Vector3 offset = separation + new Vector3(tile.x, 0.0f, tile.y) * TILE_SIZE;

			for (int i = 0; i < shifted.Length; i++)
			{
				string label = $"body {i}, frame {frame}";
				Assert.Less(Vector3.Distance(shifted[i].position + offset, reference[i].position), tolerance, "position, " + label);
				Assert.Less(Vector3.Distance(shifted[i].transform.position + offset, reference[i].transform.position), tolerance, "drawn, " + label);
				Assert.Less(Quaternion.Angle(shifted[i].rotation, reference[i].rotation), MAX_ANGLE, "rotation, " + label);
				Assert.Less(Quaternion.Angle(shifted[i].transform.rotation, reference[i].transform.rotation), MAX_ANGLE, "drawn rotation, " + label);
				Assert.AreEqual(reference[i].linearVelocity, shifted[i].linearVelocity, "velocity, " + label);
				Assert.AreEqual(reference[i].angularVelocity, shifted[i].angularVelocity, "angular velocity, " + label);
			}
		}

		private GameObject Create(string name, bool isScenePosition)
		{
			// Inactive, to set the field before Awake as a scene or a prefab does.
			GameObject target = new GameObject(name);
			_objects.Add(target);
			target.SetActive(false);
			target.transform.position = POSITION;
			JsonUtility.FromJsonOverwrite(
				isScenePosition ? "{\"_isScenePosition\":true}" : "{\"_isScenePosition\":false}",
				target.AddComponent<OriginShiftedTransform>());
			target.SetActive(true);
			return target;
		}

		private Rigidbody[] CreateBodies(RigidbodyInterpolation interpolation, float z)
		{
			Rigidbody[] bodies = new Rigidbody[2];

			for (int i = 0; i < bodies.Length; i++)
			{
				GameObject target = new GameObject($"Body {i}");
				_objects.Add(target);
				target.transform.position = POSITION + new Vector3(0.0f, i * 5.0f, z);

				if (i > 0)
				{
					target.transform.SetParent(bodies[0].transform, true);
				}

				bodies[i] = target.AddComponent<Rigidbody>();
				bodies[i].useGravity = false;
				bodies[i].linearDamping = 0.0f;
				bodies[i].interpolation = interpolation;
				bodies[i].angularDamping = 0.0f;
				bodies[i].linearVelocity = new Vector3(60.0f, 0.0f, 3.0f * i);
				bodies[i].angularVelocity = new Vector3(0.0f, 5.0f, 0.0f);
			}

			return bodies;
		}
		#endregion Internal Methods
		#endregion Methods
	}
}
