using UnityEngine;
using Unity.Mathematics;
using EcoSim;

namespace TheGame.Control
{
    public class PlayerController : MonoBehaviour
    {
        [Header("State Info")]
        public bool IsControlMode = false; // 当前是否在控制单位
        public int ControlledEntityIndex = -1;

        [Header("Camera References")]
        public Transform CameraTrans;
        // 使用一个虚拟的 Pivot 来辅助计算 RTS 模式下的位置
        private Vector3 _rtsFocusPoint;

        [Header("RTS Mode Settings")]
        public float PanSpeed = 20.0f;       // 平移速度
        public float PanBorderThickness = 10f;// 鼠标边缘检测阈值
        public float ScrollSpeed = 500.0f;   // 滚轮缩放速度
        public float RtsMinY = 5.0f;         // 最低高度
        public float RtsMaxY = 50.0f;        // 最高高度
        public bool EnableEdgePan = true;    // 是否开启边缘移动

        [Header("TPS Mode Settings")]
        public float3 CameraOffset = new Vector3(0, 1.8f, 0);
        public float MouseSensitivity = 2.0f;
        public float TpsDistance = 8.0f;
        public float TpsMinDist = 2.0f;
        public float TpsMaxDist = 20.0f;
        public float SmoothTime = 0.1f;
        public float2 AnglClip = new float2(-35f, 70f);

        [Header("Input Keys")]
        public KeyCode FlightToggleKey = KeyCode.F;
        public KeyCode JumpKey = KeyCode.Space;
        public KeyCode CrouchKey = KeyCode.LeftControl;
        public KeyCode AttackKey = KeyCode.Mouse0;
        public KeyCode CancelKey = KeyCode.Escape; // 退出控制模式

        // Runtime
        private float _yaw;
        private float _pitch;
        private Vector3 _currentVelocity;

        private void Start()
        {
            if (CameraTrans == null) CameraTrans = Camera.main.transform;

            // 初始化 RTS 聚焦点为当前摄像机前方地面
            Ray ray = new Ray(CameraTrans.position, CameraTrans.forward);
            if (Physics.Raycast(ray, out RaycastHit hit, 1000f, LayerMask.GetMask("Ground", "Default")))
            {
                _rtsFocusPoint = hit.point;
            }
            else
            {
                _rtsFocusPoint = new Vector3(0, 0, 0); // 默认
            }

            // 初始化角度
            Vector3 angles = CameraTrans.eulerAngles;
            _yaw = angles.y;
            _pitch = angles.x;
        }

        private void Update()
        {
            if (IsControlMode)
            {
                UpdateTPSMode();
            }
            else
            {
                UpdateRTSMode();
            }
        }

        private void LateUpdate()
        {
            if (IsControlMode)
            {
                UpdateTPSCamera();
            }
            else
            {
                UpdateRTSCamera();
            }
        }

        // ===================================================================================
        // RTS Mode Logic (Free Camera)
        // ===================================================================================
        private void UpdateRTSMode()
        {
            // 1. 选择单位 (Selection)
            if (Input.GetMouseButtonDown(0) && !IsPointerOverUI())
            {
                if (TrySelectEntity(out int index))
                {
                    EnterControlMode(index);
                    return; // 立即切换，不再处理 RTS 移动
                }
            }

            // 2. 平移输入 (Keyboard & Mouse Edge)
            Vector3 pos = _rtsFocusPoint;
            float dt = Time.deltaTime;

            // WASD
            if (Input.GetKey(KeyCode.W)) pos.z += PanSpeed * dt;
            if (Input.GetKey(KeyCode.S)) pos.z -= PanSpeed * dt;
            if (Input.GetKey(KeyCode.D)) pos.x += PanSpeed * dt;
            if (Input.GetKey(KeyCode.A)) pos.x -= PanSpeed * dt;

            // Edge Pan
            if (EnableEdgePan)
            {
                if (Input.mousePosition.y >= Screen.height - PanBorderThickness) pos.z += PanSpeed * dt;
                if (Input.mousePosition.y <= PanBorderThickness) pos.z -= PanSpeed * dt;
                if (Input.mousePosition.x >= Screen.width - PanBorderThickness) pos.x += PanSpeed * dt;
                if (Input.mousePosition.x <= PanBorderThickness) pos.x -= PanSpeed * dt;
            }

            // 3. 滚轮高度控制 (Zoom)
            // RTS 模式下，滚轮改变摄像机高度 Y，而不是 Distance
            float scroll = Input.GetAxis("Mouse ScrollWheel");
            // 这里我们简单地调整摄像机的高度，或者调整 FocusPoint 的 Y？
            // 通常 RTS 是改变摄像机的 Y 轴高度。
            // 但我们的逻辑是 Camera 跟随 FocusPoint。所以我们修改 Camera 相对 FocusPoint 的高度/距离。

            // 我们复用 TpsDistance 变量作为 RTS 的高度/距离参数
            TpsDistance -= scroll * ScrollSpeed * dt;
            TpsDistance = Mathf.Clamp(TpsDistance, RtsMinY, RtsMaxY);

            _rtsFocusPoint = pos; // 更新聚焦点(地面坐标)
        }

        private void UpdateRTSCamera()
        {
            // RTS 视角通常是固定的俯视，或者允许轻微旋转
            // 这里我们设定一个固定的 60度俯视
            float fixedPitch = 60.0f;
            float fixedYaw = 0.0f; // 北向

            // 如果你想允许右键旋转 RTS 视角：
            if (Input.GetMouseButton(1))
            {
                fixedYaw += Input.GetAxis("Mouse X") * MouseSensitivity; // 简单累加
                // 注意：这里需要持久化 yaw，否则每帧重置
                // 为了简单，RTS 模式暂不旋转，或者你可以添加 RTS_Yaw 变量
            }

            Quaternion rotation = Quaternion.Euler(fixedPitch, fixedYaw, 0);

            // 摄像机位置 = 聚焦点 + 反向偏移向量
            // 偏移向量长度由 TpsDistance (Zoom) 控制
            Vector3 negDistance = new Vector3(0.0f, 0.0f, -TpsDistance);
            Vector3 position = rotation * negDistance + _rtsFocusPoint;

            CameraTrans.rotation = rotation;
            // 使用 Lerp 平滑一点
            CameraTrans.position = Vector3.Lerp(CameraTrans.position, position, Time.deltaTime * 5.0f);
        }

        // ===================================================================================
        // TPS Mode Logic (Control Unit)
        // ===================================================================================
        private void UpdateTPSMode()
        {
            // 1. 退出控制
            if (Input.GetKeyDown(CancelKey))
            {
                ExitControlMode();
                return;
            }

            if (ControlledEntityIndex == -1) return;

            // 2. 功能键
            if (Input.GetKeyDown(FlightToggleKey))
            {
                EcoSimManager.Instance.CommandToggleFlight(ControlledEntityIndex);
            }

            // 3. 鼠标旋转 (Right Click or Always?)
            // TPS 模式通常一直锁定鼠标，或者右键锁定。这里沿用右键。
            if (Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxis("Mouse X") * MouseSensitivity;
                _pitch -= Input.GetAxis("Mouse Y") * MouseSensitivity;
                _pitch = Mathf.Clamp(_pitch, AnglClip.x, AnglClip.y);

                Cursor.visible = false;
                Cursor.lockState = CursorLockMode.Locked;
            }
            else
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }

            // 4. 滚轮缩放
            TpsDistance -= Input.GetAxis("Mouse ScrollWheel") * 5.0f;
            TpsDistance = Mathf.Clamp(TpsDistance, TpsMinDist, TpsMaxDist);

            // 5. 移动输入
            float h = Input.GetAxis("Horizontal");
            float v = Input.GetAxis("Vertical");
            bool jump = Input.GetKey(JumpKey);
            bool crouch = Input.GetKey(CrouchKey);
            bool attack = Input.GetKeyDown(AttackKey) && !Input.GetMouseButton(1);

            var state = EcoSimManager.Instance.AllStates[ControlledEntityIndex];

            Quaternion camRot = Quaternion.Euler(_pitch, _yaw, 0);
            Vector3 fwd = camRot * Vector3.forward;
            Vector3 right = camRot * Vector3.right;
            Vector3 moveDir = Vector3.zero;

            if (state.IsFlying)
            {
                moveDir = (fwd * v + right * h).normalized;
                if (jump) moveDir += Vector3.up;
                if (crouch) moveDir += Vector3.down;
                if (moveDir.sqrMagnitude > 1f) moveDir.Normalize();
            }
            else
            {
                fwd.y = 0; fwd.Normalize();
                right.y = 0; right.Normalize();
                moveDir = (fwd * v + right * h).normalized;
            }

            EcoSimManager.Instance.CommandPlayerInput(
                ControlledEntityIndex,
                moveDir,
                Input.GetKeyDown(JumpKey),
                crouch,
                attack
            );
        }

        private void UpdateTPSCamera()
        {
            if (ControlledEntityIndex == -1 || ControlledEntityIndex >= EcoSimManager.Instance.entityCount)
            {
                ExitControlMode();
                return;
            }

            Vector3 targetPos = EcoSimManager.Instance.AllStates[ControlledEntityIndex].Position + CameraOffset;
            Quaternion rotation = Quaternion.Euler(_pitch, _yaw, 0);
            Vector3 desiredPos = targetPos - (rotation * Vector3.forward * TpsDistance);

            // 防穿墙检测 (可选)
            // ...

            CameraTrans.position = Vector3.SmoothDamp(CameraTrans.position, desiredPos, ref _currentVelocity, SmoothTime);
            CameraTrans.rotation = rotation;
        }

        // ===================================================================================
        // Helpers
        // ===================================================================================

        private void EnterControlMode(int index)
        {
            if (index < 0 || index >= EcoSimManager.Instance.entityCount) return;

            // 1. 设置状态
            IsControlMode = true;
            ControlledEntityIndex = index;
            EcoSimManager.Instance.CommandSetPlayerControl(index, true);

            // 2. 初始化 TPS 相机角度
            // 让相机对准单位背后
            // _yaw = EcoSimManager.Instance.AllStates[index].Rotation.y; // 需要转为度数
            // 或者保持当前相机角度，平滑过渡
            // _pitch = 20f;

            Debug.Log($"[Control] Enter Control Mode: Unit {index}");
        }

        private void ExitControlMode()
        {
            if (ControlledEntityIndex != -1)
            {
                // 1. 记录最后的位置作为 RTS 的焦点，防止相机跳变
                _rtsFocusPoint = EcoSimManager.Instance.AllStates[ControlledEntityIndex].Position;

                // 2. 归还 AI
                EcoSimManager.Instance.CommandSetPlayerControl(ControlledEntityIndex, false);
            }

            IsControlMode = false;
            ControlledEntityIndex = -1;

            // 3. 恢复鼠标
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;

            Debug.Log("[Control] Exit Control Mode");
        }

        private bool TrySelectEntity(out int index)
        {
            // 依然需要解决无 Collider 的选中问题
            // 这里暂时保留 Raycast 逻辑，假设有 Debug Collider
            Ray ray = CameraTrans.GetComponent<Camera>().ScreenPointToRay(Input.mousePosition);
            if (Physics.Raycast(ray, out RaycastHit hit, 1000f))
            {
                var view = hit.collider.GetComponentInParent<EntityDebugView>();
                if (view != null)
                {
                    index = view.EntityID;
                    return true;
                }
            }
            index = -1;
            return false;
        }

        private bool IsPointerOverUI()
        {
            return UnityEngine.EventSystems.EventSystem.current != null &&
                   UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject();
        }
    }
}
