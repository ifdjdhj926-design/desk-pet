#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

namespace DeskPet.Editor
{
    public static class PetBundleExporter
    {
        [MenuItem("DeskPet/Export Selected Prefab as .petbundle")]
        public static void ExportSelected()
        {
            var obj = Selection.activeObject;
            if (obj == null)
            {
                EditorUtility.DisplayDialog("DeskPet", "Select a character Prefab in Project window first.", "OK");
                return;
            }

            string assetPath = AssetDatabase.GetAssetPath(obj);
            string id = obj.name.ToLowerInvariant().Replace(" ", "_");
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "UserData", "Characters", "vrchat", id));
            Directory.CreateDirectory(outDir);

            var build = new AssetBundleBuild
            {
                assetBundleName = $"{id}.petbundle",
                assetNames = new[] { assetPath }
            };

            UnityEditor.BuildPipeline.BuildAssetBundles(outDir, new[] { build }, BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
            Debug.Log($"[PetBundleExporter] Exported {id}.petbundle to {outDir}");
        }
    }
}
#endif
