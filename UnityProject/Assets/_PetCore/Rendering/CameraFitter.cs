using DeskPet.Loaders;
using UnityEngine;
using System.Collections.Generic;

namespace DeskPet.Rendering
{
    /// <summary>
    /// T1.1 相机自适应：基于角色实际世界包围盒反算相机距离，
    /// 使不同身高角色在窗口内的高度占比稳定在 manifest.camera.targetHeightRatio（默认 70%）。
    /// </summary>
    public sealed class CameraFitter
    {
        public Camera Camera { get; }
        public Bounds LastBounds { get; private set; }
        public float LastDistance { get; private set; }
        public float LastYawDeg { get; private set; }
        public float LastPitchDeg { get; private set; }

        private Transform _headBone;
        private float _baseMargin = 1.25f;
        private float _targetHeightRatio = 0.70f;
        private float _activeMargin = 1.25f;
        private bool _isFaceView;
        private Dictionary<string, float> _actionMargins;
        // P0-fix：用户通过 camera/set distance 手动指定的基础视距（-1 = 未指定，仍用精确公式）。
        // 有值时 actionMargins 只在其上乘倍率 margin/_baseMargin，动作结束回到该视距。
        private float _customBaseDistance = -1f;
        // 无自定义视距时，FitToBounds 算出的基础距离（= max(dh, dw*_baseMargin)），供 actionMargins 倍率公式使用。
        private float _fitBaseDistance = 2.6f;
        // 最近一次 ApplyActionMargin 收到的 clip 名：face 特写期间记下，离开 face 时补应用。
        private string _lastClipName = string.Empty;

        private static readonly Bounds FallbackBounds =
            new Bounds(Vector3.up * 0.8f, new Vector3(0.6f, 1.6f, 0.6f));

        public CameraFitter(Camera cam)
        {
            Camera = cam;
            if (Camera != null)
            {
                Camera.nearClipPlane = 0.05f;
            }
            LastBounds = FallbackBounds;
            LastDistance = 2.6f;
        }

        public void FitToInstance(PetCharacterInstance inst)
        {
            if (Camera == null || inst == null) return;

            _headBone = FindHeadBone(inst.Root);
            Bounds bounds = inst.ComputeBodyBounds();
            PetManifest.CameraSection camera = inst.Manifest?.camera;

            float ratio = Mathf.Clamp(camera?.targetHeightRatio ?? 0.70f, 0.3f, 0.95f);
            float margin = Mathf.Max(1.0f, camera?.margin ?? 1.25f);
            float pitch = camera?.pitchDeg ?? 0f;

            _baseMargin = margin;
            _targetHeightRatio = ratio;
            _actionMargins = camera?.actionMargins;
            _activeMargin = -1f;
            FitToBounds(bounds, ratio, margin, pitch);
        }

        public void FitToBounds(Bounds bounds, float targetHeightRatio, float margin, float pitchDeg)
        {
            if (Camera == null) return;

            LastBounds = bounds;

            float aspect = Mathf.Max(0.01f, Camera.aspect);
            float halfFovV = Camera.fieldOfView * 0.5f * Mathf.Deg2Rad;
            float halfFovH = Mathf.Atan(Mathf.Tan(halfFovV) * aspect);

            float height = Mathf.Max(0.2f, bounds.size.y);
            float width = Mathf.Max(0.05f, bounds.size.x);

            // 主约束：角色高度精确占视口高度的 targetHeightRatio（默认 70%）。
            // 次约束：横向留出 margin 余量，避免宽角色/竖窗被裁切；两者取更远者。
            float distanceForHeight = height / (2f * targetHeightRatio * Mathf.Tan(halfFovV));
            float distanceForWidth = (width * margin) / (2f * Mathf.Tan(halfFovH));
            float distance = Mathf.Max(distanceForHeight, distanceForWidth);

            LastDistance = Mathf.Clamp(distance, 0.3f, 50f);
            _fitBaseDistance = LastDistance;
            _targetHeightRatio = targetHeightRatio;
            _baseMargin = margin;
            _activeMargin = margin;
            SetPreset("front", LastYawDeg, pitchDeg, LastDistance);
            // FitToBounds 的 SetPreset 用了 customDist=LastDistance（非用户指定），这里复位用户自定义视距
            _customBaseDistance = -1f;
        }

        /// <summary>front / yaw45 / yaw135 / back / face，或传自定义 yaw 走 customYawDeg。</summary>
        public void SetPreset(string preset, float customYawDeg = 0f, float customPitchDeg = 0f, float customDist = -1f, bool keepBaseDistance = false)
        {
            if (Camera == null) return;

            bool wasFaceView = _isFaceView;
            bool isFace = string.Equals(preset, "face", System.StringComparison.OrdinalIgnoreCase);
            _isFaceView = isFace;
            float yaw = preset switch
            {
                "front" => 0f,
                "face" => customYawDeg,
                "yaw45" => 45f,
                "yaw135" => 135f,
                "back" => 180f,
                _ => customYawDeg
            };

            float distance = customDist > 0f
                ? customDist
                : (isFace ? 0.52f : LastDistance);

            LastYawDeg = yaw;
            LastPitchDeg = customPitchDeg;
            if (!isFace) LastDistance = distance;
            if (!isFace && customDist > 0f && !keepBaseDistance)
            {
                // P6-fix3：动作 margin 生效期间手动缩放传入的是“当前显示距离”，先除回倍率再记基础视距
                float activeRatio = _activeMargin > 0.001f ? _activeMargin / Mathf.Max(0.001f, _baseMargin) : 1f;
                _customBaseDistance = distance / Mathf.Max(0.001f, activeRatio);
            }

            Vector3 target = LastBounds.center;
            if (isFace)
            {
                if (_headBone != null)
                    target = _headBone.position + Vector3.up * 0.05f;
                else
                    target.y = LastBounds.max.y - LastBounds.size.y * 0.14f;
            }
            Quaternion rotation = Quaternion.Euler(customPitchDeg, yaw, 0f);
            Camera.transform.position = target + rotation * (Vector3.back * distance);
            Camera.transform.LookAt(target, Vector3.up);

            // P0-fix：离开 face 特写时补应用期间被早退跳过的 actionMargins（否则 Climb 等漏拉远）
            if (wasFaceView && !isFace) ApplyActionMargin(_lastClipName);
        }

        /// <summary>
        /// P5：大幅动作（Climb / CameraAround 等）按 manifest.camera.actionMargins 自动拉远相机；
        /// 切回默认动作时恢复基础 margin；不覆盖 face 特写机位。
        /// </summary>
        public void ApplyActionMargin(string clipName)
        {
            _lastClipName = clipName ?? string.Empty;
            if (Camera == null) return;
            if (_isFaceView) return;

            float margin = _baseMargin;
            if (_actionMargins != null && !string.IsNullOrEmpty(clipName))
            {
                foreach (KeyValuePair<string, float> kv in _actionMargins)
                {
                    if (string.Equals(kv.Key, clipName, System.StringComparison.OrdinalIgnoreCase) && kv.Value > margin)
                        margin = kv.Value;
                }
            }
            if (Mathf.Abs(margin - _activeMargin) < 0.001f) return;
            _activeMargin = margin;

            // P1-fix：统一为“相对基准距离倍率” distance = baseDistance * (margin / _baseMargin)。
            // 旧公式只把 margin 乘在宽度项 dw 上；对 height 主导的皮肤（dw*margin 仍 < dh）1.45/1.85 几乎不生效。
            // baseDistance = 用户自定义基础视距（若有）或 FitToBounds 的基准距离；与 _customBaseDistance 路径同一条公式。
            float baseDistance = _customBaseDistance > 0f ? _customBaseDistance : _fitBaseDistance;
            float distance = baseDistance * (margin / Mathf.Max(0.001f, _baseMargin));
            distance = Mathf.Clamp(distance, 0.3f, 50f);
            SetPreset("custom", LastYawDeg, LastPitchDeg, distance, keepBaseDistance: true);
        }

        private static Transform FindHeadBone(GameObject root)
        {
            if (root == null) return null;
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            string[] preferred = { "Head_M", "Head", "Bip001 Head", "Bip001Head", "Bip001_Head", "J_Bip_C_Head" };
            for (int p = 0; p < preferred.Length; p++)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && string.Equals(all[i].name, preferred[p], System.StringComparison.OrdinalIgnoreCase))
                        return all[i];
                }
            }
            return null;
        }
    }
}
