using UnityEngine;
using Unity.Cinemachine;

namespace Oxipital
{
	/// <summary>
	/// Manual camera: placed by hand, from the console or Chataigne (position and rotation in world space), eased by
	/// smoothTime. CameraController creates it at Play ("Manual Camera target", with a "CM Manual Camera" under the
	/// controller) when its scene or prefab has none, so no scene needs editing.
	/// </summary>
	public class ManualMovement : CameraMovement
	{
		[Header("Manual")]
		[Tooltip("World position of the camera")]
		public Vector3 position = new Vector3(0, 0, -10);
		[Tooltip("World rotation of the camera (Euler degrees)")]
		public Vector3 rotation = Vector3.zero;
		[Tooltip("Seconds to ease to a new position or rotation (0 = at once)")]
		[Min(0)] public float smoothTime = 0.5f;

		Vector3 _velocity;
		Vector3 _startPosition, _startRotation;
		// Field values last applied: a change since then was sent from outside (console, preset, Chataigne)
		Vector3 _appliedPosition, _appliedRotation;
		Quaternion _rotation;

		/// <summary>Builds a manual camera next to the controller's other camera targets.</summary>
		public static ManualMovement Create(CameraController controller, CameraMovement noiseFrom)
		{
			Transform parent = controller.transform.parent != null ? controller.transform.parent : controller.transform;
			var target = new GameObject("Manual Camera target");
			target.transform.SetParent(parent, false);

			var cm = new GameObject("CM Manual Camera");
			cm.transform.SetParent(controller.transform, false);
			var vcam = cm.AddComponent<CinemachineCamera>();
			vcam.Priority = 0;
			var perlin = cm.AddComponent<CinemachineBasicMultiChannelPerlin>();
			if (noiseFrom != null && noiseFrom.virtualCamera != null)
			{
				var other = noiseFrom.virtualCamera.GetComponentInChildren<CinemachineBasicMultiChannelPerlin>();
				if (other != null)
					perlin.NoiseProfile = other.NoiseProfile;
				vcam.Lens = noiseFrom.virtualCamera.Lens;
			}

			var manual = target.AddComponent<ManualMovement>();
			manual.virtualCamera = vcam;
			manual.type = CameraController.CameraMovementType.Manual;
			return manual;
		}

		public override void Init()
		{
			base.Init();
			type = CameraController.CameraMovementType.Manual;
			_startPosition = position;
			_startRotation = rotation;
			Place(true);
			_isActive = false;
		}

		void Update()
		{
			if (_isActive)
				Place(false);
		}

		void Place(bool now)
		{
			Quaternion target = Quaternion.Euler(rotation);
			if (now || smoothTime <= 0)
			{
				transform.position = position;
				_rotation = target;
				_velocity = Vector3.zero;
			}
			else
			{
				transform.position = Vector3.SmoothDamp(transform.position, position, ref _velocity, smoothTime);
				// Same time constant as SmoothDamp, framerate independent
				_rotation = Quaternion.Slerp(_rotation, target, 1 - Mathf.Exp(-4f * Time.deltaTime / smoothTime));
			}
			transform.rotation = _rotation;
			_appliedPosition = position;
			_appliedRotation = rotation;
			if (virtualCamera != null)
				virtualCamera.transform.SetPositionAndRotation(transform.position, _rotation);
		}

		public override void Reset(float duration)
		{
			position = _startPosition;
			rotation = _startRotation;
		}

		public override void UpdateZOffset(float offset)
		{
			// The manual camera has no distance to a target: its position is set directly
		}

		public override void SetActive(bool activate, float duration = 0)
		{
			base.SetActive(activate, duration);
		}

		public override void SetCameraTransform(Vector3 cameraPosition, Quaternion cameraRotation)
		{
			// Take over exactly where the previous camera was. A position or rotation sent along with the switch to
			// Manual (same message, a preset) stays the target and the camera eases there from the handed pose;
			// otherwise the fields take the handed pose, so the camera stays where it was.
			bool sent = position != _appliedPosition || rotation != _appliedRotation;
			Vector3 targetPosition = position, targetRotation = rotation;
			position = cameraPosition;
			rotation = cameraRotation.eulerAngles;
			Place(true);
			if (sent)
			{
				position = targetPosition;
				rotation = targetRotation;
			}
		}
	}
}
