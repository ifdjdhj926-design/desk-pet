using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using DeskPet.Loaders;
using UnityEngine;

namespace DeskPet.Physics
{
    /// <summary>
    /// Engine v21 — 新游戏角色的"活人感"自动 SpringBone 挂载钩子（非 GFL2）。
    /// <para>
    /// 只在 game != "gfl2" 且 manifest.physics.springChains 为空时工作：
    /// 扫描当前骨架，按安全骨骼前缀（hair / skirt / ribbon(piao,cape,sleeve,belt) / tail）筛出
    /// 真正被蒙皮使用、有子骨的候选根，生成既有 schema 的 PetManifest.SpringChainRule 追加到
    /// 内存里的 manifest.physics.springChains，之后照常由 CompositePhysicsRig → 现有
    /// SpringBoneRigBuilder.Build(...) 构建/每帧步进/碰撞体避障（不改 SpringBoneRigBuilder 一行）。
    /// 显式 springChains 一非空就直接跳过（manifest 永远优先）。GFL2 直接跳过（不启用自动行为）。
    /// </para>
    /// <para>
    /// 互斥：与 CompositePhysicsRig.CollectClaimedBones 相同的规则（仅 xpbdCloth.enabled 时生效）
    /// 在 AutoSpring 层先算出一份 claimed 子树集合；落在 claimed 骨或其子树内的候选被剔除，
    /// 因此加入规则后 SpringBoneRigBuilder 的 OverlapCount 仍为 0（构建期它还会再断言一次）。
    /// 另外严格排除 root/pelvis/spine/neck/head/脸/四肢/指骨/武器/发饰（pin/band/clip/headband）
    /// 以及非蒙皮 Transform / 带 Renderer 的 mesh 节点。
    /// </para>
    /// </summary>
    public sealed class AutoSpringBoneHook
    {
        // 名字里出现任一 token 的 Transform 一律不做自动 spring（即使同时含 hair/skirt）。
        private static readonly string[] ForbiddenTokens =
        {
            "root", "pelvis", "pelv", "hips", "spine", "chest", "neck", "head", "jaw", "lip", "brow",
            "tongue", "eye", "teeth", "tooth", "clavicle", "shoulder", "upperarm", "forearm", "hand",
            "finger", "thumb", "thigh", "calf", "knee", "foot", "toe", "ankle", "arm", "leg",
            "weapon", "wpn", "prop", "sword", "shield", "umbrella",
            "hairpin", "hairband", "hairclip", "headband", "shadow", "ornament", "accent",
        };

        // 输出顺序固定（确定性）
        private static readonly string[] GroupOrder = { "hair", "ribbon", "skirt", "tail" };

        // v22 B4 — WuWa-only stabilization (manifest.game == "wuwa" only; GFL2 / other games keep the exact v21 path).
        // v21 generic defaults (hair 0.45/0.52/0.06, ribbon 0.48/0.52/0.05, skirt 0.55/0.55/0.02) are under-damped for the
        // WuWa skeleton (long 5-15cm UE bones, no usable auto colliders): discrete spring eigenvalues are complex
        // (|lambda| ~= 0.69) -> ringing + whip after every pose switch. WuWa uses higher stiffness + much higher drag:
        // drag 0.82 / stiffness 0.72 -> real eigenvalues ~0.72 / 0.28 (monotonic decay, no overshoot).
        private const float WuwaHairStiffness = 0.72f;
        private const float WuwaHairDrag = 0.82f;
        private const float WuwaHairGravity = 0.06f;
        private const float WuwaRibbonStiffness = 0.72f;
        private const float WuwaRibbonDrag = 0.82f;
        private const float WuwaRibbonGravity = 0.05f;
        private const float WuwaSkirtStiffness = 0.75f;
        private const float WuwaSkirtDrag = 0.82f;
        private const float WuwaSkirtGravity = 0.03f;
        private const float WuwaTailStiffness = 0.70f;
        private const float WuwaTailDrag = 0.82f;
        private const float WuwaTailGravity = 0.05f;
        // v22 B4 — WuWa 'coiled ornament' skip: some UE reference-pose ribbon chains are wound in a tight spiral
        // (wuwa_1507 Bone_Piao101_R..Bone_Piao120_R: 20 bones, 789 deg total turn, extent 0.17m; wuwa_1109
        // Bone_Piao004_M..: 19 bones, 598 deg). The spring's aim-feedback rest target is unstable on a >=1-turn coil:
        // the tip slowly unwinds to a 180 deg fold in Idle even with zero colliders. Such a chain is a wrapped ornament,
        // not a hanging strand -> skip the whole single-child line (all its bones) for WuWa only.
        private const int WuwaCoilMinBones = 12;
        private const float WuwaCoilMinTurnDeg = 360f;

        private readonly List<string> _addedGroups = new List<string>();

        /// <summary>是否真的向 manifest 追加了自动规则。</summary>
        public bool Applied { get; private set; }
        /// <summary>追加的 SpringChainRule 条数（每个 group 一条聚合 rootPattern）。</summary>
        public int RuleCount { get; private set; }
        /// <summary>通过全部筛选的候选 Transform 计数（含同名重复）。</summary>
        public int CandidateTransformCount { get; private set; }
        /// <summary>因位于 XPBD claimed 子树被排除的候选数。</summary>
        public int SkippedClaimedCount { get; private set; }
        /// <summary>v22 B4: WuWa 螺旋饰带整链跳过计数（候选 Transform 数）。</summary>
        public int SkippedCoilCount { get; private set; }
        /// <summary>跳过原因（显式 springChains / gfl2 / no_safe_candidates ...）。</summary>
        public string SkipReason { get; private set; } = "";
        public IReadOnlyList<string> AddedGroups => _addedGroups;
        public string Summary { get; private set; } = "";

        private AutoSpringBoneHook() { }

        /// <summary>
        /// 若适用：扫描 → 生成规则 → 追加到 manifest.physics.springChains（内存）。
        /// 必须在 new CompositePhysicsRig(...) 之前调用。永不抛异常（内部 catch 后跳过）。
        /// </summary>
        public static AutoSpringBoneHook TryAttach(GameObject root, PetManifest manifest)
        {
            var hook = new AutoSpringBoneHook();
            try
            {
                hook.Run(root, manifest);
            }
            catch (Exception ex)
            {
                hook.Applied = false;
                hook.SkipReason = "exception";
                Debug.LogWarning("[AutoSpring] skipped: " + ex.Message);
            }
            return hook;
        }

        private void Run(GameObject root, PetManifest manifest)
        {
            if (root == null || manifest == null) { SkipReason = "null_input"; return; }
            if (string.Equals(manifest.game, "gfl2", StringComparison.OrdinalIgnoreCase))
            {
                SkipReason = "gfl2";   // 绝不启用 GFL2 自动行为（其显式 springChains 照旧由原 builder 处理）
                return;
            }
            if (string.Equals(manifest.loader, "vrm", StringComparison.OrdinalIgnoreCase)) { SkipReason = "vrm"; return; }
            if (manifest.physics == null) { SkipReason = "no_physics"; return; }
            if (manifest.physics.springChains != null && manifest.physics.springChains.Count > 0)
            {
                SkipReason = "explicit_springChains";
                return;
            }

            // 仅作为真实蒙皮骨（smr.bones）的 Transform 才允许驱动，杜绝 mesh 节点/分组空节点
            var skinnedBones = new HashSet<Transform>();
            SkinnedMeshRenderer[] smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < smrs.Length; i++)
            {
                SkinnedMeshRenderer smr = smrs[i];
                if (smr == null || smr.bones == null) continue;
                for (int b = 0; b < smr.bones.Length; b++)
                    if (smr.bones[b] != null) skinnedBones.Add(smr.bones[b]);
            }
            if (skinnedBones.Count == 0) { SkipReason = "no_skinned_bones"; return; }

            HashSet<Transform> claimed = CollectClaimedBones(root, manifest);
            bool wuwa = string.Equals(manifest.game, "wuwa", StringComparison.OrdinalIgnoreCase);

            var namesByGroup = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t.parent == null) continue;
                string group = ClassifyGroup(t.name);
                if (group == null) continue;

                if (IsInClaimedSubtree(t, claimed)) { SkippedClaimedCount++; continue; }
                if (t.childCount == 0) continue;                       // 链尾由父链自动入队；不单独成链
                if (!skinnedBones.Contains(t)) continue;               // 必须是蒙皮 joint
                if (t.GetComponent<Renderer>() != null) continue;      // mesh 物体，绝不当骨骼

                if (wuwa && IsWuwaCoiledChainBone(t)) { SkippedCoilCount++; continue; }

                CandidateTransformCount++;
                List<string> names;
                if (!namesByGroup.TryGetValue(group, out names))
                {
                    names = new List<string>();
                    namesByGroup[group] = names;
                }
                if (seenNames.Add(t.name)) names.Add(t.name);
            }

            if (namesByGroup.Count == 0) { SkipReason = "no_safe_candidates"; return; }

            if (manifest.physics.springChains == null)
                manifest.physics.springChains = new List<PetManifest.SpringChainRule>();

            var sb = new StringBuilder();
            for (int g = 0; g < GroupOrder.Length; g++)
            {
                string group = GroupOrder[g];
                if (!namesByGroup.TryGetValue(group, out List<string> names) || names.Count == 0) continue;

                manifest.physics.springChains.Add(CreateRule(group, names, wuwa));
                _addedGroups.Add(group);
                RuleCount++;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(group).Append(':').Append(names.Count);
            }

            if (RuleCount == 0) { SkipReason = "no_safe_candidates"; return; }

            Applied = true;
            Summary = sb.ToString();
            SkipReason = "";
            Debug.Log("[AutoSpring] applied game=" + manifest.game + " rules=" + RuleCount +
                      " candidates=" + CandidateTransformCount + " claimedSkipped=" + SkippedClaimedCount +
                      (SkippedCoilCount > 0 ? " coilSkipped=" + SkippedCoilCount : "") +
                      " groups=[" + Summary + "] (existing SpringBoneRigBuilder; overlap must stay 0)");
        }

        /// <summary>
        /// v22 B4 (WuWa only): 判断该骨是否位于“单子链 ≥ WuwaCoilMinBones 且静止姿态累计转角 > WuwaCoilMinTurnDeg”的螺旋饰带里。
        /// 先沿单子父链爬到链顶（父节点只有 1 个子节点才算同一条链），再从链顶沿唯一子节点累积相邻骨方向夹角。
        /// 这类链是缠绕在手臂/头上的卷曲饰带：spring 的 rest 目标不是垂坠方向而是螺旋，逐帧 aim 反馈会把末端卷到 180°。
        /// 返回 true 时该候选骨不进入 rootPattern（整条链一起被排除，不会残留链尾几根骨单独起链）。
        /// </summary>
        private static bool IsWuwaCoiledChainBone(Transform t)
        {
            if (t == null) return false;
            Transform top = t;
            int guard = 0;
            while (top.parent != null && top.parent.childCount == 1 && guard++ < 512) top = top.parent;

            int count = 0;
            float turn = 0f;
            Vector3 prevDir = Vector3.zero;
            bool hasPrev = false;
            Transform cur = top;
            while (cur != null && guard++ < 1024)
            {
                count++;
                if (cur.childCount != 1) break;
                Transform child = cur.GetChild(0);
                Vector3 d = child.position - cur.position;
                if (d.sqrMagnitude > 1e-10f)
                {
                    d.Normalize();
                    if (hasPrev) turn += Vector3.Angle(prevDir, d);
                    prevDir = d;
                    hasPrev = true;
                }
                cur = child;
            }
            return count >= WuwaCoilMinBones && turn > WuwaCoilMinTurnDeg;
        }

        /// <summary>安全骨骼名前缀分类（大小写无关）。不属于 hair/skirt/ribbon/tail 或命中禁止 token 返回 null。</summary>
        private static string ClassifyGroup(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string lower = name.ToLowerInvariant();

            for (int i = 0; i < ForbiddenTokens.Length; i++)
            {
                if (lower.IndexOf(ForbiddenTokens[i], StringComparison.Ordinal) >= 0) return null;
            }

            if (lower.IndexOf("hair", StringComparison.Ordinal) >= 0) return "hair";
            if (lower.IndexOf("skirt", StringComparison.Ordinal) >= 0) return "skirt";
            if (lower.IndexOf("ribbon", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("piao", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("cape", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("sleeve", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("belt", StringComparison.Ordinal) >= 0) return "ribbon";
            if (lower.IndexOf("tail", StringComparison.Ordinal) >= 0) return "tail";
            return null;
        }

        private static PetManifest.SpringChainRule CreateRule(string group, List<string> names, bool wuwa)
        {
            float stiffness, drag, gravity;
            switch (group)
            {
                case "skirt":
                    stiffness = 0.55f; drag = 0.55f; gravity = 0.02f; break;
                case "ribbon":
                    stiffness = 0.48f; drag = 0.52f; gravity = 0.05f; break;
                case "tail":
                    stiffness = 0.42f; drag = 0.55f; gravity = 0.05f; break;
                default: // hair
                    stiffness = 0.45f; drag = 0.52f; gravity = 0.06f; break;
            }
            if (wuwa)
            {
                // v22 B4: WuWa-only tuning (higher stiffness, much higher drag).
                switch (group)
                {
                    case "skirt":
                        stiffness = WuwaSkirtStiffness; drag = WuwaSkirtDrag; gravity = WuwaSkirtGravity; break;
                    case "ribbon":
                        stiffness = WuwaRibbonStiffness; drag = WuwaRibbonDrag; gravity = WuwaRibbonGravity; break;
                    case "tail":
                        stiffness = WuwaTailStiffness; drag = WuwaTailDrag; gravity = WuwaTailGravity; break;
                    default: // hair
                        stiffness = WuwaHairStiffness; drag = WuwaHairDrag; gravity = WuwaHairGravity; break;
                }
            }

            var sb = new StringBuilder();
            sb.Append("^(?:");
            for (int i = 0; i < names.Count; i++)
            {
                if (i > 0) sb.Append('|');
                sb.Append(Regex.Escape(names[i]));
            }
            sb.Append(")$");

            return new PetManifest.SpringChainRule
            {
                group = group,
                rootPattern = sb.ToString(),
                stiffness = stiffness,
                drag = drag,
                gravity = gravity,
                followAnimation = true,
                // v22.3: explicit WuWa collider-group association (WuWa-only; other games stay "auto").
                // hair/ribbon -> upper body set (head/neck/chest/shoulders + pelvis/thighs);
                // skirt/tail -> lower body set (pelvis/abdomen/thighs/calves).
                colliderGroup = wuwa ? ((group == "skirt" || group == "tail") ? "lower" : "upper") : "auto",
            };
        }

        /// <summary>与 CompositePhysicsRig.CollectClaimedBones 相同语义：仅 xpbdCloth.enabled 时按 claimBonePatterns 展开整棵子树。</summary>
        private static HashSet<Transform> CollectClaimedBones(GameObject root, PetManifest manifest)
        {
            var claimed = new HashSet<Transform>();
            PetManifest.XpbdClothConfig cfg = manifest?.physics?.xpbdCloth;
            if (cfg == null || !cfg.enabled || cfg.claimBonePatterns == null || cfg.claimBonePatterns.Count == 0)
                return claimed;

            var regexes = new List<Regex>();
            for (int i = 0; i < cfg.claimBonePatterns.Count; i++)
            {
                string p = cfg.claimBonePatterns[i];
                if (string.IsNullOrEmpty(p)) continue;
                try { regexes.Add(new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)); }
                catch (ArgumentException) { }
            }
            if (regexes.Count == 0) return claimed;

            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null) continue;
                for (int r = 0; r < regexes.Count; r++)
                {
                    if (regexes[r].IsMatch(t.name))
                    {
                        MarkSubtreeClaimed(t, claimed);
                        break;
                    }
                }
            }
            return claimed;
        }

        private static void MarkSubtreeClaimed(Transform node, HashSet<Transform> claimed)
        {
            if (node == null) return;
            var stack = new Stack<Transform>();
            stack.Push(node);
            while (stack.Count > 0)
            {
                Transform t = stack.Pop();
                if (t == null || !claimed.Add(t)) continue;
                for (int i = 0; i < t.childCount; i++) stack.Push(t.GetChild(i));
            }
        }

        private static bool IsInClaimedSubtree(Transform bone, HashSet<Transform> claimed)
        {
            if (claimed == null || claimed.Count == 0 || bone == null) return false;
            for (Transform t = bone; t != null; t = t.parent)
                if (claimed.Contains(t)) return true;
            return false;
        }
    }
}