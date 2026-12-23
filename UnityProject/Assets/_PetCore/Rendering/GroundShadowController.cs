using DeskPet.Bootstrap;
using DeskPet.Loaders;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeskPet.Rendering
{
    /// <summary>
    /// v22.4 桌面轻量体验：可开关的地面接触软阴影（blob shadow）。
    /// 仅在 DesktopPrefs.GroundShadow=true 时创建并跟随当前角色；默认关闭，因此不改既有基线、
    /// 截图与命中测试。使用内置 Sprites/Default 无光照透明 shader，不新增采样器、不新增 always-included。
    /// 相机默认水平（pitch≈0），真正水平的地面片几乎不可见，因此这里用「绕 Y 朝向相机的竖直椭圆片」
    /// 贴在脚底（经典 2D 接触阴影做法）。每个角色实例只做一次 ComputeBodyBounds（BakeMesh 较贵），
    /// 之后只随相机 yaw 转向。
    /// </summary>
    public sealed class GroundShadowController : MonoBehaviour
    {
        private const int TextureSize = 96;
        private const string BlobObjectName = "DesktopGroundShadowBlob";

        private PetCharacterManager _manager;
        private PetCharacterInstance _lastInstance;
        private Transform _blob;
        private Mesh _mesh;
        private Material _material;
        private Texture2D _texture;
        private bool _built;

        public bool IsBuilt => _built;
        public bool Visible => _blob != null && _blob.gameObject.activeSelf;

        public void Initialize(PetCharacterManager manager)
        {
            _manager = manager;
        }

        private void LateUpdate()
        {
            bool want = DesktopPrefs.GroundShadow;
            PetCharacterInstance inst = _manager != null ? _manager.Current : null;
            if (!want || inst == null)
            {
                if (_blob != null && _blob.gameObject.activeSelf) _blob.gameObject.SetActive(false);
                _lastInstance = null;
                return;
            }

            if (!_built) Build();
            if (_blob == null) return;

            if (!ReferenceEquals(inst, _lastInstance))
            {
                _lastInstance = inst;
                ApplyBounds(inst);
            }
            if (!_blob.gameObject.activeSelf) _blob.gameObject.SetActive(true);
            Camera cam = Camera.main;
            if (cam != null)
                _blob.rotation = Quaternion.Euler(0f, cam.transform.eulerAngles.y, 0f);
        }

        private void ApplyBounds(PetCharacterInstance inst)
        {
            Bounds b = inst.ComputeBodyBounds();
            float width = Mathf.Clamp(b.size.x * 1.05f, 0.30f, 2.4f);
            if (float.IsNaN(width) || float.IsInfinity(width)) width = 0.6f;
            if (float.IsNaN(b.center.x) || float.IsNaN(b.center.z) || float.IsNaN(b.min.y)) return;
            float height = Mathf.Clamp(width * 0.42f, 0.12f, 0.75f);
            _blob.position = new Vector3(b.center.x, b.min.y + 0.02f, b.center.z);
            _blob.localScale = new Vector3(width, height, 1f);
        }

        private void Build()
        {
            _built = true;
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null) shader = Shader.Find("UI/Default");
            if (shader == null)
            {
                Debug.LogWarning("[GroundShadowController] Sprites/Default shader unavailable; ground shadow disabled");
                return;
            }

            _texture = BuildBlobTexture();
            _material = new Material(shader) { name = "GroundShadowBlobMat" };
            _material.mainTexture = _texture;
            _material.color = Color.white;
            _mesh = BuildQuadMesh();

            var go = new GameObject(BlobObjectName);
            go.transform.SetParent(transform, false);
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = new Vector3(0.6f, 0.25f, 1f);

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _material;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.allowOcclusionWhenDynamic = false;

            _blob = go.transform;
            _blob.gameObject.SetActive(false);
        }

        private static Mesh BuildQuadMesh()
        {
            var mesh = new Mesh { name = "GroundShadowBlobMesh" };
            // 竖直椭圆片（XY 平面），由 LateUpdate 绕 Y 转向相机；脚底接触阴影的标准 2D 做法。
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
            };
            mesh.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Texture2D BuildBlobTexture()
        {
            var tex = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, false);
            tex.name = "GroundShadowBlobTexture";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var pixels = new Color[TextureSize * TextureSize];
            for (int y = 0; y < TextureSize; y++)
            {
                for (int x = 0; x < TextureSize; x++)
                {
                    float dx = ((x + 0.5f) / TextureSize) * 2f - 1f;
                    float dy = ((y + 0.5f) / TextureSize) * 2f - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float t = Mathf.Clamp01(1f - r);
                    float soft = t * t * (3f - 2f * t);
                    float alpha = Mathf.Min(0.62f, soft * 0.62f);
                    pixels[y * TextureSize + x] = new Color(0.05f, 0.045f, 0.06f, alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private void OnDestroy()
        {
            if (_material != null) Destroy(_material);
            if (_texture != null) Destroy(_texture);
            if (_mesh != null) Destroy(_mesh);
        }
    }
}