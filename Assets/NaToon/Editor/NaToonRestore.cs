#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace lilToon
{
    // A short-lived preview of the bindings that can be restored without editing any asset.
    public sealed class NaToonRestore
    {
        private const string Link = "NaToonOrigin51_";
        private readonly GameObject root;
        private readonly List<Action> replacements = new List<Action>();
        private readonly HashSet<Object> skipped = new HashSet<Object>();
        internal readonly List<Action> Controllers = new List<Action>();
        internal readonly HashSet<Material> RestoredSources = new HashSet<Material>();
        public int MaterialSlots { get; private set; }
        public int Meshes { get; private set; }
        public int ControllerSlots => Controllers.Count;
        public int Skipped => skipped.Count;
        public bool HasChanges => replacements.Count + Controllers.Count > 0;
        private readonly bool whole;
        private bool animated;
        private string folder;

        internal void Skip(Object asset) => skipped.Add(asset);

        // Bind the source record to this specific copy. Copying a .meta label to a
        // different controller/mesh must not give it the original's identity.
        private static string Prefix(Object asset) => Link + NaToonAvatarTool.ComputeSourceAssetKey(asset) + "_";

        private static string OriginalKey(Object asset)
        {
            var prefix = Prefix(asset);
            return AssetDatabase.GetLabels(asset).FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal))
                ?.Substring(prefix.Length).Replace('_', ':');
        }

        internal static void RecordSource(Object copy, Object source)
        {
            if (copy == null || source == null || copy == source) return;
            string key = OriginalKey(source) ?? NaToonAvatarTool.ComputeSourceAssetKey(source);
            if (string.IsNullOrEmpty(key) || key == NaToonAvatarTool.ComputeSourceAssetKey(copy)) return;
            string label = Prefix(copy) + key.Replace(':', '_');
            var labels = AssetDatabase.GetLabels(copy);
            if (!labels.Contains(label))
                AssetDatabase.SetLabels(copy, labels.Where(l => !l.StartsWith(Link, StringComparison.Ordinal)).Append(label).ToArray());
        }

        internal static T SourceOf<T>(Object copy) where T : Object
        {
            string key = OriginalKey(copy);
            if (string.IsNullOrEmpty(key)) return null;
            string path = AssetDatabase.GUIDToAssetPath(key.Split(':')[0]);
            if (string.IsNullOrEmpty(path)) return null;
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<T>()
                .FirstOrDefault(x => x != copy && NaToonAvatarTool.ComputeSourceAssetKey(x) == key);
        }

        // Once the last clone has been detached, remember its folder for this avatar only.
        // Unsaved objects have no stable scene identity, so keep those hints session-local.
        private static string FolderKey(GameObject avatar, out bool saved)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(avatar);
            saved = id.targetObjectId != 0 && !string.IsNullOrEmpty(avatar.scene.path);
            return "NaToon.Folder." + Hash128.Compute(Application.dataPath + "|" +
                (saved ? id.ToString() : avatar.GetInstanceID().ToString()));
        }

        internal static string PreviousFolder(GameObject avatar)
        {
            if (avatar == null) return null;
            string key = FolderKey(avatar, out bool saved);
            string guid = saved ? EditorPrefs.GetString(key, "") : SessionState.GetString(key, "");
            if (string.IsNullOrEmpty(guid)) return null;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            return AssetDatabase.IsValidFolder(path) ? path : null;
        }

        private static void Replace(Object owner, Action change)
        {
            Undo.RecordObject(owner, "Restore NaToon bindings");
            change();
            EditorUtility.SetDirty(owner);
            PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
        }

        public NaToonRestore(GameObject avatar, IEnumerable<Material> selected = null)
        {
            if (avatar == null) throw new ArgumentNullException(nameof(avatar));
            root = avatar;
            whole = selected == null;
            var scope = whole ? null : new HashSet<Material>(selected);
            var originals = new Dictionary<Material, Material>();
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                var mats = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var mat = mats[i];
                    if (mat == null || (!whole && !scope.Contains(mat))) continue;
                    if (!originals.TryGetValue(mat, out var original))
                    {
                        bool fake = NaToonAvatarTool.IsLilToonFakeShadowMaterial(mat) &&
                            !NaToonAvatarTool.IsActiveFakeShadow(mat) && mat.GetTag(NaToonAvatarTool.SourceGuidTagKey, false, "") != "";
                        if (!fake && NaToonMaterialOwnership.ClassifySourceMaterial(mat) != NaToonMaterialEligibility.AlreadyNaToon)
                            continue;
                        original = NaToonAvatarTool.FindOriginalMaterial(mat, fake);
                        originals[mat] = original;
                        if (original == null) Skip(mat);
                    }
                    if (original == null) continue;
                    string path = AssetDatabase.GetAssetPath(mat);
                    if (folder == null && path.StartsWith("Assets/NaToon_Materials/", StringComparison.Ordinal))
                        folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
                    mats[i] = original;
                    RestoredSources.Add(original);
                    MaterialSlots++;
                    changed = true;
                }
                if (changed) replacements.Add(() => Replace(renderer, () => renderer.sharedMaterials = mats));
                if (whole) PlanMesh(renderer);
            }
            if (whole) NaToonAnimationRemapper.PlanControllerRestore(avatar, this);
            else animated = NaToonAnimationRemapper.SwapMaterials(avatar).Any(scope.Contains);
        }

        private void PlanMesh(Renderer renderer)
        {
            if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) return;
            Mesh mesh = NaToonHairNormalBaker.GetSharedMesh(renderer);
            if (mesh == null || !AssetDatabase.Contains(mesh)) return;
            string path = AssetDatabase.GetAssetPath(mesh);
            if (OriginalKey(mesh) == null && !(path.StartsWith("Assets/NaToon_BakedMeshes/", StringComparison.Ordinal)
                && path.EndsWith("_HairUV7.asset", StringComparison.Ordinal))) return;
            Mesh original = SourceOf<Mesh>(mesh);
            if (original == null) { Skip(mesh); return; }
            if (renderer is SkinnedMeshRenderer skinned)
                replacements.Add(() => Replace(skinned, () => skinned.sharedMesh = original));
            else
            {
                var filter = renderer.GetComponent<MeshFilter>();
                replacements.Add(() => Replace(filter, () => filter.sharedMesh = original));
            }
            Meshes++;
        }

        public string Summary => $"材质槽 {MaterialSlots} 个，头发网格 {Meshes} 个，动画控制器绑定 {ControllerSlots} 处。" +
            (Skipped == 0 ? "" : $"\n无法确认原件，保留 {Skipped} 项（{string.Join("、", skipped.Take(5).Select(x => x.name))}）。");

        internal bool Confirm()
        {
            string title = whole ? "还原整个角色" : "还原选中材质";
            if (!HasChanges)
            {
                EditorUtility.DisplayDialog(title, "没有可还原的绑定。\n" + Summary, "知道了");
                return false;
            }
            string detail = whole ? "将重新绑定原始资源。控制器副本上的后续编辑会留在副本中。" :
                "只替换这个角色上使用所选材质的全部材质槽，保留网格和动画绑定。";
            if (animated) detail += "\n换装动画引用了所选材质，播放时可能切回 NaToon。";
            if (!EditorUtility.DisplayDialog(title, $"「{root.name}」\n{Summary}\n\n{detail}\n保留所有副本，支持撤销。", "还原", "取消"))
                return false;
            Apply();
            return true;
        }

        public void Apply()
        {
            if (!HasChanges) return;
            if (root == null || EditorUtility.IsPersistent(root) || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("请在编辑模式下选择场景中的角色。");
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("NaToon 还原");
            try
            {
                foreach (var bind in Controllers) bind();
                foreach (var replace in replacements) replace();
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
            }
            catch
            {
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                throw;
            }
            if (folder != null)
            {
                string key = FolderKey(root, out bool saved);
                string guid = AssetDatabase.AssetPathToGUID(folder);
                if (saved) EditorPrefs.SetString(key, guid);
                else SessionState.SetString(key, guid);
            }
            foreach (var item in skipped) Debug.LogWarning($"[NaToon] 未找到可靠的原件，已保留 {item.name}", item);
            Debug.Log("[NaToon] 还原完成。" + Summary, root);
            SceneView.RepaintAll();
        }
    }
}
#endif
