using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Cinemachine;
using UnityEngine.Serialization;

namespace Oxipital
{
    public class CameraController : MonoBehaviour
    {
        // New types go at the end: Unity and the Chataigne module store the index
        public enum CameraMovementType { Orbital, Spaceship, Sensor, Spline, Manual }

        // Exposed to Chataigne but unused (Graphy is shown by the project's ToolsManager.activateGraphy)
        public bool renderMainWindow = true;

        [Header("General Parameters")]
        public Transform lookAtTarget;
        public new Camera camera;
        public CinemachineBrain cinemachineBrain;
        public bool orthographic = false;
        public float fov;
        public float orthoSize = 2;
        public float followZOffset;
        public float resetDuration;

        [Header("Camera type")]
        public CameraMovementType cameraType;
        [Range(0, 20)]
        public float cameraTransitionDuration;

        public OrbitalMovement orbitalCamera;
        public SpaceshipMovement spaceshipCamera;
        [FormerlySerializedAs("handsCamera")]
        public SensorMovement sensorCamera;
        // Optional : rides a spline handed by the scene (SplineMovement.SetSpline)
        public SplineMovement splineCamera;
        [Tooltip("Camera placed by hand (position, rotation). Created at Play when empty.")]
        public ManualMovement manualCamera;
        [Range(0, 5)]
        public float cameraNoiseGain;
        [Range(0, 5)]
        public float cameraNoiseFrequency;

        [Header("Xwing")]
        public bool showXwing;
        // Optional : object shown with the spaceship camera
        public GameObject xWing;

        // Legacy: the pfc Dome Tools rig (Dome Creator). Replaced by CameraProjection (Dome180 / Dome210 / DomeWarp on
        // Main Camera); kept while projects still use it (Soledad's film). Not marked [Obsolete]: that would warn in
        // this package and in those projects.
        [Header("Legacy dome (Dome Tools)")]
        [Tooltip("Obsolete, replaced by CameraProjection on Main Camera. On: the pfc Dome Tools rig renders (Main Camera off). Read once, when this component is enabled.")]
        public bool isFullDome = false;
        [Tooltip("Obsolete, replaced by CameraProjection. The Dome Tools rig, switched off when isFullDome is off. Optional.")]
        public GameObject domeCameraRig;

        private List<CameraMovement> _cameraList;
        private CameraMovement _activeCamera;

        private void OnEnable()
        {

            _cameraList = new List<CameraMovement>();
            _cameraList.Add(orbitalCamera);
            _cameraList.Add(spaceshipCamera);
            _cameraList.Add(sensorCamera);
            if (splineCamera != null)
                _cameraList.Add(splineCamera);
            if (manualCamera == null)
                manualCamera = ManualMovement.Create(this, orbitalCamera);
            _cameraList.Add(manualCamera);

            foreach (CameraMovement c in _cameraList)
            {
                if (c != null)
                    c.Init();
            }

            SwitchCamera(cameraType);

            if(isFullDome)
            {
                camera.enabled = false;
            }
            else if (domeCameraRig != null)
            {
                domeCameraRig.transform.parent.gameObject.SetActive(false);
            }
        }

        // Update is called once per frame
        void Update()
        {
            // Switch camera type here
            if (_activeCamera != null && cameraType != _activeCamera.type)
            {
                SwitchCamera(cameraType);
            }

            if (xWing != null)
                xWing.SetActive(showXwing);

            // Update camera transition duration
            if (cinemachineBrain != null)
            {
                var blend = cinemachineBrain.DefaultBlend;
                blend.Time = cameraTransitionDuration;
                cinemachineBrain.DefaultBlend = blend;
            }

            // Update noise parameters in all camera
            foreach (CameraMovement c in _cameraList)
            {
                if (c != null)
                    c.UpdateNoiseParameter(cameraNoiseGain, cameraNoiseFrequency);
            }

            // Distance and lens at frame rate (in FixedUpdate, a zoom driven from Chataigne stepped at 50 Hz)
            foreach (CameraMovement c in _cameraList)
            {
                if (c != null && c.IsActive)
                {
                    c.UpdateZOffset(followZOffset);

                    if(!isFullDome)
                    {
                        if (orthographic)
                        {
                            camera.orthographic = true;
                            c.UpdateOrthoSize(orthoSize);

                        }
                        else
                        {
                            camera.orthographic = false;
                            c.UpdateFOV(fov);
                        }
                    }
                }
            }
        }

        // Physics movements (the spaceship's rigidbody forces) at the physics rate; the others move in their own Update
        private void FixedUpdate()
        {
            foreach (CameraMovement c in _cameraList)
            {
                if (c != null && c.IsActive)
                    c.UpdateMovement();
            }
        }

        void SwitchCamera(CameraMovementType type)
        {
            bool hadActiveCamera = _activeCamera != null;
            Vector3 cameraPosition = Vector3.zero;
            Quaternion cameraRotation = Quaternion.identity;

            CameraMovement previousCamera = _activeCamera;
            if (_activeCamera)
            {
                cameraPosition = _activeCamera.virtualCamera.transform.position;
                cameraRotation = _activeCamera.virtualCamera.transform.rotation;
                _activeCamera.SetActive(false);
            }

            // Activate the selected camera
            switch (type)
            {
                case CameraMovementType.Orbital:
                    _activeCamera = orbitalCamera;
                    break;
                case CameraMovementType.Spaceship:
                    _activeCamera = spaceshipCamera;
                    break;
                case CameraMovementType.Sensor:
                    _activeCamera = sensorCamera;
                    break;
                case CameraMovementType.Spline:
                    _activeCamera = splineCamera;
                    break;
                case CameraMovementType.Manual:
                    _activeCamera = manualCamera;
                    break;
            }

            // A project whose Cameras object has no camera of that type: stay on the previous one
            if (_activeCamera == null)
            {
                Debug.LogWarning("CameraController: no " + type + " camera");
                _activeCamera = previousCamera;
                if (_activeCamera != null)
                {
                    cameraType = _activeCamera.type;
                    _activeCamera.SetActive(true, cameraTransitionDuration);
                }
                return;
            }

            // Hand off the outgoing camera's pose to the incoming one so the
            // Cinemachine blend starts from where the view actually was, instead
            // of jumping to whatever stale transform the incoming camera had.
            // Skip this on the very first activation so each camera keeps its
            // designed starting pose instead of snapping to zero/identity.
            if (hadActiveCamera)
                _activeCamera.SetCameraTransform(cameraPosition, cameraRotation);

            _activeCamera.SetActive(true, cameraTransitionDuration);
        }

        public void ResetCameraPosition()
        {
            foreach (CameraMovement c in _cameraList)
            {
                if (c != null && c.IsActive)
                    c.Reset(resetDuration);
            }
        }
    }
}
