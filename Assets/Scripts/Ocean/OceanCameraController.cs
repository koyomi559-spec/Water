using UnityEngine;

namespace Water.Ocean
{
    /// <summary>
    /// 海洋测试用简易摄像机运动控制器（仅在 PlayMode 生效，不修改 EditMode 机位）。
    /// <para>
    /// 用途：配合 FFTOceanSurface 仅跟随 Main Camera 的特性，方便在 Game View 自由巡航，
    /// 或在 Scene View（可切 Shaded Wireframe）俯视验证径向网格跟随、包围盒更新与波浪相位连续性。
    /// 操作：
    /// - WASD / 方向键：水平移动，Q / E：下降 / 上升，按住 Shift 加速；
    /// - 按住鼠标右键拖动：旋转视角；
    /// - Tab（或勾选 Auto Cruise）：开关自动巡航（默认大圆弧巡航，方便切去 Scene View 观察）；
    /// - R：复位到进入 PlayMode 时的初始位置与朝向。
    /// </para>
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class OceanCameraController : MonoBehaviour
    {
        public enum CruisePattern
        {
            Circle,
            Straight
        }

        [Header("Manual Flight (WASD / QE / RMB)")]
        [SerializeField, Min(0.1f)] private float moveSpeed = 24f;
        [SerializeField, Min(1f)] private float fastMultiplier = 3f;
        [SerializeField, Min(0.1f)] private float lookSensitivity = 2.2f;
        [SerializeField] private float minHeight = 1.5f;

        [Header("Auto Cruise (Press Tab to Toggle)")]
        [SerializeField] private bool autoCruise;
        [SerializeField] private CruisePattern cruisePattern = CruisePattern.Circle;
        [SerializeField, Min(1f)] private float cruiseSpeed = 35f;
        [SerializeField, Min(10f)] private float cruiseRadius = 180f;

        private Vector3 initialPosition;
        private Quaternion initialRotation;
        private Vector3 cruisePivot;
        private float yaw;
        private float pitch;
        private float cruiseAngle;

        private void Awake()
        {
            initialPosition = transform.position;
            initialRotation = transform.rotation;
            SyncAnglesFromTransform();
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.R))
            {
                ResetToInitialPose();
                return;
            }

            if (Input.GetKeyDown(KeyCode.Tab))
                SetAutoCruise(!autoCruise);

            if (autoCruise)
            {
                UpdateAutoCruise(Time.deltaTime);
                return;
            }

            UpdateManualFlight(Time.deltaTime);
        }

        /// <summary>开关自动巡航；开启时以当前位置前方为圆心（Circle）或沿当前水平朝向直线推进（Straight）。</summary>
        public void SetAutoCruise(bool enabled)
        {
            autoCruise = enabled;
            if (!autoCruise)
                return;

            Vector3 flatRight = transform.right;
            flatRight.y = 0f;
            if (flatRight.sqrMagnitude < 1e-4f)
                flatRight = Vector3.right;
            else
                flatRight.Normalize();

            cruisePivot = transform.position + flatRight * cruiseRadius;
            Vector3 fromPivot = transform.position - cruisePivot;
            cruiseAngle = Mathf.Atan2(fromPivot.z, fromPivot.x);
        }

        /// <summary>复位到进入 PlayMode 时的初始机位并关闭自动巡航。</summary>
        public void ResetToInitialPose()
        {
            autoCruise = false;
            transform.SetPositionAndRotation(initialPosition, initialRotation);
            SyncAnglesFromTransform();
        }

        private void UpdateAutoCruise(float deltaTime)
        {
            if (cruisePattern == CruisePattern.Straight)
            {
                Vector3 forward = transform.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude < 1e-4f)
                    forward = Vector3.forward;
                else
                    forward.Normalize();

                Vector3 nextPos = transform.position + forward * (cruiseSpeed * deltaTime);
                nextPos.y = Mathf.Max(minHeight, nextPos.y);
                transform.position = nextPos;
                return;
            }

            float angularSpeed = cruiseSpeed / Mathf.Max(10f, cruiseRadius);
            cruiseAngle += angularSpeed * deltaTime;
            Vector3 offset = new Vector3(Mathf.Cos(cruiseAngle) * cruiseRadius, 0f, Mathf.Sin(cruiseAngle) * cruiseRadius);
            Vector3 pos = cruisePivot + offset;
            pos.y = Mathf.Max(minHeight, transform.position.y);
            Vector3 tangent = new Vector3(-Mathf.Sin(cruiseAngle), 0f, Mathf.Cos(cruiseAngle));
            transform.position = pos;
            if (tangent.sqrMagnitude > 1e-4f)
            {
                yaw = Mathf.Atan2(tangent.x, tangent.z) * Mathf.Rad2Deg;
                transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }
        }

        private void UpdateManualFlight(float deltaTime)
        {
            if (Input.GetMouseButton(1))
            {
                yaw += Input.GetAxis("Mouse X") * lookSensitivity;
                pitch = Mathf.Clamp(pitch - Input.GetAxis("Mouse Y") * lookSensitivity, -85f, 85f);
                transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }

            float forwardInput = Input.GetAxisRaw("Vertical");
            float rightInput = Input.GetAxisRaw("Horizontal");
            float upInput = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);

            Vector3 moveDir = transform.forward * forwardInput + transform.right * rightInput + Vector3.up * upInput;
            if (moveDir.sqrMagnitude > 1f)
                moveDir.Normalize();

            float speed = moveSpeed * (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? fastMultiplier : 1f);
            Vector3 nextPos = transform.position + moveDir * (speed * deltaTime);
            nextPos.y = Mathf.Max(minHeight, nextPos.y);
            transform.position = nextPos;
        }

        private void SyncAnglesFromTransform()
        {
            Vector3 euler = transform.eulerAngles;
            yaw = euler.y;
            pitch = euler.x > 180f ? euler.x - 360f : euler.x;
            pitch = Mathf.Clamp(pitch, -85f, 85f);
        }
    }
}
