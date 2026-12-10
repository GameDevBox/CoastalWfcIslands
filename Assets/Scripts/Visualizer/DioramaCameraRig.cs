using UnityEngine;
using UnityEngine.InputSystem;

namespace CoastalWfc.Visualizer
{
    /// <summary>
    /// Smooth isometric-style diorama orbit camera with mouse orbit, scroll zoom, and turntable mode.
    /// Uses Unity's Input System directly so it works cleanly in Unity 6 without extra bindings.
    /// </summary>
    public sealed class DioramaCameraRig : MonoBehaviour
    {
        [Header("Target & Framing")]
        public Vector3 LookTarget = new Vector3(0f, 1.15f, 0f);
        public float Yaw = 38f;
        public float Pitch = 34f;
        public float Distance = 14.5f;
        public float MinDistance = 7.5f;
        public float MaxDistance = 26f;

        [Header("Motion")]
        public bool AutoTurntable = true;
        public float TurntableSpeed = 9f;
        public float OrbitSensitivity = 0.28f;
        public float ZoomSensitivity = 0.012f;
        public float SmoothTime = 9f;

        private float _targetYaw;
        private float _targetPitch;
        private float _targetDistance;

        private void Awake()
        {
            _targetYaw = Yaw;
            _targetPitch = Pitch;
            _targetDistance = Distance;
            ApplyImmediate();
        }

        public void SetFraming(Vector3 lookTarget, float yaw, float pitch, float distance)
        {
            LookTarget = lookTarget;
            Yaw = _targetYaw = yaw;
            Pitch = _targetPitch = pitch;
            Distance = _targetDistance = distance;
            ApplyImmediate();
        }

        public void ApplyImmediate()
        {
            Quaternion rot = Quaternion.Euler(Pitch, Yaw, 0f);
            transform.position = LookTarget + rot * new Vector3(0f, 0f, -Distance);
            transform.LookAt(LookTarget);
        }

        private void LateUpdate()
        {
            var mouse = Mouse.current;
            bool dragging = false;

            if (mouse != null)
            {
                if (mouse.rightButton.isPressed || mouse.middleButton.isPressed)
                {
                    dragging = true;
                    Vector2 delta = mouse.delta.ReadValue();
                    _targetYaw += delta.x * OrbitSensitivity;
                    _targetPitch = Mathf.Clamp(_targetPitch - delta.y * OrbitSensitivity, 16f, 72f);
                }

                float scrollY = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scrollY) > 0.01f)
                {
                    _targetDistance = Mathf.Clamp(_targetDistance - scrollY * ZoomSensitivity, MinDistance, MaxDistance);
                }
            }

            if (AutoTurntable && !dragging)
            {
                _targetYaw += TurntableSpeed * Time.deltaTime;
            }

            float lerp = 1f - Mathf.Exp(-SmoothTime * Time.deltaTime);
            Yaw = Mathf.Lerp(Yaw, _targetYaw, lerp);
            Pitch = Mathf.Lerp(Pitch, _targetPitch, lerp);
            Distance = Mathf.Lerp(Distance, _targetDistance, lerp);
            ApplyImmediate();
        }
    }
}
