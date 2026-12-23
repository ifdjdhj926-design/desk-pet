using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using DeskPet.Bootstrap;
using DeskPet.Loaders;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeskPet.Rendering
{
    /// <summary>
    /// 材质绑定与外部贴图挂载器（T1.3）。
    /// 基于 sharedMaterials 显式实例化并通过 owner.TrackAsset 追踪全部 Material 与 Texture2D，
    /// 确保切换角色时 0 泄漏。
    /// </summary>
    public static class MaterialBinder
    {
        /// <summary>预先按 hidePatterns 禁用隐藏网格，便于在 MaterialBinder.Apply 之前初始化 partGroups。</summary>
        public static int ApplyHidePatterns(GameObject root, PetManifest manifest)
        {
            if (root == null || manifest?.rendering?.meshRules?.hidePatterns == null) return 0;
            List<Regex> hideRegexes = CompilePatterns(manifest.rendering.meshRules.hidePatterns);
            if (hideRegexes.Count == 0) return 0;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            int hidden = 0;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled) continue;
                if (MatchesAny(r.name, hideRegexes) || MatchesAnyAncestor(r.transform, root.transform, hideRegexes))
                {
                    r.enabled = false;
                    hidden++;
                }
            }
            return hidden;
        }

        public static void Apply(GameObject root, PetManifest manifest, ShaderProfileRegistry registry, PetCharacterInstance owner)
        {
            if (root == null) return;
            ApplyRenderers(root, root.GetComponentsInChildren<Renderer>(true), manifest, registry, owner);
        }

        public static void ApplyRenderers(GameObject root, IReadOnlyList<Renderer> renderers, PetManifest manifest, ShaderProfileRegistry registry, PetCharacterInstance owner)
        {
            if (root == null || renderers == null || manifest?.rendering == null) return;

            // 没有 owner 就没有释放责任方：此时绝不能 new Material / new Texture2D，
            // 否则这些资产会脱离 PetCharacterInstance 的生命周期管理，切换角色时永久泄漏。
            if (owner == null)
            {
                Debug.LogWarning("[MaterialBinder] owner is null; material/texture binding skipped to avoid untracked asset leak.");
                return;
            }

            PetManifest.MeshRules rules = manifest.rendering.meshRules ?? new PetManifest.MeshRules();
            Shader targetShader = registry != null ? registry.Resolve(manifest.rendering.shaderProfile) : null;

            List<Regex> hideRegexes = CompilePatterns(rules.hidePatterns);
            List<Regex> doubleSidedRegexes = CompilePatterns(rules.doubleSided);
            List<Regex> blendedRegexes = CompilePatterns(rules.blendedQueue);
            List<Regex> transparentRegexes = CompilePatterns(rules.transparentQueue);

            string texturesRoot = ResolveTexturesRoot(manifest);
            var textureCache = owner?.SharedTextureCache ?? new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, PetManifest.MaterialOverride> activePartMatStates = owner?.GetActivePartMaterialOverrides();
            var baseOverrideRegexes = CompileOverrideRegexes(manifest.rendering.materialOverrides);
            var stateOverrideRegexes = CompileOverrideRegexes(activePartMatStates);

            int diagBound = 0;
            int diagSrcNull = 0;
            int diagSrcShaderNull = 0;
            int diagOverrideHit = 0;
            int diagTexApplied = 0;
            int diagHiddenSkipped = 0;
            int diagCompressed = 0;
            int diagCacheHit = 0;
            int diagForceOpaque = 0;
            int diagSolidAlpha = 0;
            int diagRampMode = 0;
            int diagFaceSdf = 0;
            string diagFirstShader = null;
            string diagSourceShader = null;
            string diagFirstMatName = null;
            for (int rIdx = 0; rIdx < renderers.Count; rIdx++)
            {
                Renderer r = renderers[rIdx];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || owner.IsRendererBound(r)) continue;

                // 跳过自身或祖先节点命中 hidePatterns 的隐藏网格，避免为不可见部件（如 P2/P3/Dorm/Vfx）加载外部贴图
                if (MatchesAny(r.name, hideRegexes) || MatchesAnyAncestor(r.transform, root.transform, hideRegexes))
                {
                    r.enabled = false;
                    diagHiddenSkipped++;
                    continue;
                }

                Material[] sharedMats = r.sharedMaterials;
                if (sharedMats == null || sharedMats.Length == 0) continue;

                Material[] boundMats = new Material[sharedMats.Length];
                for (int i = 0; i < sharedMats.Length; i++)
                {
                    Material src = sharedMats[i];
                    if (src == null) diagSrcNull++;
                    else if (src.shader == null) diagSrcShaderNull++;
                    if (i == 0 && rIdx == 0 && src != null) diagFirstMatName = src.name;
                    Material m;
                    if (src == null)
                    {
                        // glTFast 在打包版里可能拿到 null 材质：它内部按 Shader.Find 解析 URP/Lit，
                        // 而 URP/Lit 被 BuildPipeline 主动排除出 Always Included（29 万变体）→ 解析失败 → null。
                        // 空槽位必须用目标 shader 现造材质，否则渲染器落到内置错误材质（纯品红）。
                        if (targetShader == null)
                        {
                            boundMats[i] = null;
                            continue;
                        }
                        m = new Material(targetShader) { name = r.name + "_mat" + i };
                        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
                    }
                    else
                    {
                        m = new Material(src) { name = src.name };
                    }

                    owner?.TrackAsset(m);
                    boundMats[i] = m;

                    PetManifest.MaterialOverride matOverride = FindMaterialOverride(manifest.rendering.materialOverrides, m.name, r.name, baseOverrideRegexes);
                    Shader resolvedShader = targetShader;
                    if (matOverride != null && !string.IsNullOrEmpty(matOverride.shaderVariant) && registry != null)
                    {
                        Shader variantShader = registry.Resolve(matOverride.shaderVariant);
                        if (variantShader != null) resolvedShader = variantShader;
                    }

                    if (resolvedShader != null && m.shader != resolvedShader)
                    {
                        Texture baseTex = m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap")
                            : (m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null);
                        Color baseCol = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor")
                            : (m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white);

                        m.shader = resolvedShader;
                        if (baseTex != null && m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", baseTex);
                        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", baseCol);
                    }

                    // 全局 textureSlots 兜底贴图
                    if (manifest.rendering.textureSlots != null && manifest.rendering.textureSlots.Count > 0)
                    {
                        ApplyTextureDict(m, manifest.rendering.textureSlots, texturesRoot, textureCache, owner, ref diagCompressed, ref diagCacheHit);
                    }

                    bool isTransparent = false;
                    bool forceNoOutline = false;
                    string matLower = m.name != null ? m.name.ToLowerInvariant() : string.Empty;
                    bool isGfl2 = string.Equals(manifest.game, "gfl2", StringComparison.OrdinalIgnoreCase);

                    // 1. 先应用通用规则与材质名启发式作为默认值（后续 manifest.materialOverrides 拥有最高优先级）
                    if (MatchesAny(m.name, doubleSidedRegexes) || MatchesAny(r.name, doubleSidedRegexes))
                    {
                        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
                    }

                    bool isEyeBlendOverlay = false;
                    if (matLower.Contains("eyenewadd") || matLower.Contains("eyeblend_add"))
                    {
                        isTransparent = true;
                        isEyeBlendOverlay = true;
                        forceNoOutline = true;
                        // 眼部叠加层必须排在 Opaque 眼球(2000)之后、Transparent 帽子/薄纱/眼镜(3000)之前，防止高光穿透草帽/头纱
                        m.renderQueue = (int)RenderQueue.Geometry + 21;
                        if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
                        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
                        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0f);
                        if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)BlendMode.One);
                        if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)BlendMode.One);
                        if (m.HasProperty("_SrcBlendAlpha")) m.SetFloat("_SrcBlendAlpha", (float)BlendMode.Zero);
                        if (m.HasProperty("_DstBlendAlpha")) m.SetFloat("_DstBlendAlpha", (float)BlendMode.One);
                        if (m.HasProperty("_SpecialMode")) m.SetFloat("_SpecialMode", 1f);
                        // v22.5 WS8: no longer GFL2-only. ZZZ reuses the same shared eye atlas layout where the
                        // top band (Unity V > 0.56) is a pure-white base reserved for the Multiply layer, so the
                        // Add layer must clip its highlight mask there too (manifest materialOverrides still win).
                        if (m.HasProperty("_EyeAddClipV")) m.SetFloat("_EyeAddClipV", 0.56f);
                    }
                    else if (matLower.Contains("eyehl") || matLower.Contains("eyeblend_hl"))
                    {
                        // v22.5 WS8: ZZZ Eye Highlights overlay (premultiplied _SpecialMode 6). Do NOT change its
                        // queue/blend/outline here (manifest overrides + _ZWrite=0 already place it after the eye);
                        // only seed the shared-atlas top-strip clip so the atlas' white base margin cannot leak
                        // into the highlight layer. 0.56 is a default: a manifest _EyeAddClipV value overrides it.
                        if (m.HasProperty("_EyeAddClipV")) m.SetFloat("_EyeAddClipV", 0.56f);
                    }
                    else if (matLower.Contains("eyenewmul") || matLower.Contains("eyeblend_multiply"))
                    {
                        isTransparent = true;
                        isEyeBlendOverlay = true;
                        forceNoOutline = true;
                        m.renderQueue = (int)RenderQueue.Geometry + 20;
                        if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
                        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
                        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0f);
                        if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)BlendMode.DstColor);
                        if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)BlendMode.Zero);
                        if (m.HasProperty("_SrcBlendAlpha")) m.SetFloat("_SrcBlendAlpha", (float)BlendMode.Zero);
                        if (m.HasProperty("_DstBlendAlpha")) m.SetFloat("_DstBlendAlpha", (float)BlendMode.One);
                        if (m.HasProperty("_SpecialMode")) m.SetFloat("_SpecialMode", 2f);
                    }
                    else if (matLower.Contains("eyenew") || matLower.EndsWith("_eye") || matLower.Contains("_eye_"))
                    {
                        forceNoOutline = true;
                        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
                        if (m.HasProperty("_SpecialMode")) m.SetFloat("_SpecialMode", 3f);
                        // glTFast 给眼白/虹膜材质默认 Queue=3000；必须在叠层之前把虹膜拉回 Geometry(2000)，
                        // 否则 2020/2021 的 Multiply/Add 高光会先画、再被虹膜整片盖掉（瞳孔高光消失）。
                        m.renderQueue = (int)RenderQueue.Geometry;
                        if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 1f);
                    }
                    else if (matLower.Contains("eyelash"))
                    {
                        forceNoOutline = true;
                        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
                        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.25f);
                    }
                    else if (matLower.Contains("faceuber") || (matLower.Contains("face") && !matLower.Contains("_head")))
                    {
                        forceNoOutline = true;
                        if (m.HasProperty("_SpecialMode")) m.SetFloat("_SpecialMode", 4f);
                        if (m.HasProperty("_NormalStrength")) m.SetFloat("_NormalStrength", 0f);
                    }
                    else if (MatchesAny(m.name, blendedRegexes) || MatchesAny(r.name, blendedRegexes))
                    {
                        isTransparent = true;
                        m.renderQueue = (int)RenderQueue.Transparent;
                        if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
                        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0f);
                    }
                    else if (MatchesAny(m.name, transparentRegexes) || MatchesAny(r.name, transparentRegexes))
                    {
                        isTransparent = true;
                        m.renderQueue = (int)RenderQueue.Transparent;
                        if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
                    }

                    // 2. 按材质名应用 manifest.materialOverrides（最高优先级，绝不被上方启发式覆盖）
                    if (matOverride != null)
                    {
                        diagOverrideHit++;
                        diagTexApplied += ApplyTextureDict(m, matOverride.textures, texturesRoot, textureCache, owner, ref diagCompressed, ref diagCacheHit);
                        if (matOverride.floats != null)
                        {
                            foreach (KeyValuePair<string, float> kv in matOverride.floats)
                            {
                                if (m.HasProperty(kv.Key)) m.SetFloat(kv.Key, kv.Value);
                            }

                            if (!isEyeBlendOverlay && matOverride.floats.TryGetValue("_ZWrite", out float ovZWrite))
                            {
                                bool isVeilOv = matOverride.floats.TryGetValue("_SpecialMode", out float spOv) && spOv >= 4.5f && spOv < 5.5f;
                                if (ovZWrite <= 0.5f)
                                {
                                    isTransparent = true;
                                    if (m.renderQueue < (int)RenderQueue.Transparent)
                                        m.renderQueue = (int)RenderQueue.Transparent;
                                }
                                else if (!isVeilOv)
                                {
                                    isTransparent = false;
                                    m.renderQueue = (int)RenderQueue.Geometry;
                                }
                            }
                            if (matOverride.floats.TryGetValue("_SpecialMode", out float ovMode))
                            {
                                if (ovMode > 0.5f && ovMode < 2.5f)
                                {
                                    isTransparent = true;
                                    isEyeBlendOverlay = true;
                                    m.renderQueue = (int)RenderQueue.Geometry + (ovMode < 1.5f ? 21 : 20);
                                }
                                else if (ovMode >= 4.5f && ovMode < 5.5f)
                                {
                                    isTransparent = true;
                                    if (m.renderQueue < (int)RenderQueue.Transparent)
                                        m.renderQueue = (int)RenderQueue.Transparent;
                                }
                            }
                        }
                        if (matOverride.colors != null)
                        {
                            foreach (KeyValuePair<string, float[]> kv in matOverride.colors)
                            {
                                if (m.HasProperty(kv.Key) && TryToColor(kv.Value, out Color col))
                                    m.SetColor(kv.Key, col);
                            }
                        }

                        // v22.8 ZZZ：regionPalettes / tightsProfile / native mat id 展平（仅写 shader 已声明的属性）。
                        ApplyZzzOverrides(m, matOverride);
                    }

                    // v22.9 ZZZ / v22.10 Endfield / v22.15 SCSP：确保 EyeThroughHair Pass 默认关闭，仅 _EyeThroughAlpha > 0 的眉眼材质开启（0 多余 DrawCall）。
                    if (m.shader != null &&
                        (string.Equals(m.shader.name, ShaderProfileRegistry.ZzzToonShaderName, StringComparison.Ordinal) ||
                         string.Equals(m.shader.name, ShaderProfileRegistry.EndfieldToonShaderName, StringComparison.Ordinal) ||
                         string.Equals(m.shader.name, ShaderProfileRegistry.ScspToonShaderName, StringComparison.Ordinal)))
                    {
                        bool enableEyeThrough = m.HasProperty("_EyeThroughAlpha") && m.GetFloat("_EyeThroughAlpha") > 0.001f;
                        m.SetShaderPassEnabled("EyeThroughHair", enableEyeThrough);
                    }

                    // v22.14 Snowbreak / v22.15 SCSP：仅对显式开启 _TwoPassTrans > 0.5 的薄纱/半透明材质启用 VeilBack (SRPDefaultUnlit) 背面 Pass，其余材质 0 多余 DrawCall。
                    if (m.shader != null &&
                        (string.Equals(m.shader.name, ShaderProfileRegistry.SnowbreakToonShaderName, StringComparison.Ordinal) ||
                         string.Equals(m.shader.name, ShaderProfileRegistry.ScspToonShaderName, StringComparison.Ordinal)))
                    {
                        bool enableVeilBack = m.HasProperty("_TwoPassTrans") && m.GetFloat("_TwoPassTrans") > 0.5f;
                        m.SetShaderPassEnabled("SRPDefaultUnlit", enableVeilBack);
                    }

                    // 2.5 若当前存在激活的 partGroup 材质状态（如涉水/涂油），叠加到刚绑定的延迟渲染器上
                    if (activePartMatStates != null)
                    {
                        PetManifest.MaterialOverride stateOv = FindMaterialOverride(activePartMatStates, m.name, r.name, stateOverrideRegexes);
                        if (stateOv != null)
                        {
                            ApplyMaterialOverrideProperties(m, stateOv, texturesRoot, textureCache, owner, ref diagCompressed, ref diagCacheHit);
                        }
                    }

                    // v21 Worker1: Gakumas native _ShadeMap / _HighlightMap is a non-GFL2 opt-in (shader defaults 0).
                    // Belt-and-braces: every GFL2 material is pinned off regardless of any stray manifest value.
                    if (isGfl2 && m.HasProperty("_ShadeMapStrength"))
                    {
                        m.SetFloat("_ShadeMapStrength", 0f);
                        if (m.HasProperty("_HighlightMapStrength")) m.SetFloat("_HighlightMapStrength", 0f);
                    }

                    // P0-2 v20: opt-in only; honor _ForceOpaqueAlpha only for a genuinely opaque, non-legacy GFL2 final state.
                    if (m.HasProperty("_ForceOpaqueAlpha") && m.GetFloat("_ForceOpaqueAlpha") > 0.5f)
                    {
                        float fZWrite = m.HasProperty("_ZWrite") ? m.GetFloat("_ZWrite") : 1f;
                        float fCutoff = m.HasProperty("_Cutoff") ? m.GetFloat("_Cutoff") : 0f;
                        float fMode = m.HasProperty("_SpecialMode") ? m.GetFloat("_SpecialMode") : 0f;
                        bool fEyeOverlay = fMode > 0.5f && fMode < 2.5f;
                        bool fVeil = fMode >= 4.5f && fMode < 5.5f;
                        bool fStocking = m.HasProperty("_UseStockingFalloff") && m.GetFloat("_UseStockingFalloff") > 0.5f;
                        bool allow = !isGfl2 && !isTransparent && !isEyeBlendOverlay && !fEyeOverlay && !fVeil && !fStocking
                                     && fZWrite > 0.5f && fCutoff <= 0.001f;
                        if (allow)
                        {
                            isTransparent = false;
                            m.renderQueue = (int)RenderQueue.Geometry;
                        }
                        else
                        {
                            m.SetFloat("_ForceOpaqueAlpha", 0f);
                        }
                    }

                    // v22.1 P0: non-GFL2 solid-alpha gate. Diffuse atlas alpha in WuWa (and several other
                    // non-GFL2 games) stores cutout/roughness masks (~0.40), not final opacity. Those materials
                    // have ZWrite=1 and are NOT transparent; the shader must still write alpha=1 after clip()
                    // so desktop text cannot show through body/skin/stockings. Truly transparent/veil/eye-overlay
                    // materials and all GFL2 materials are excluded.
                    if (m.HasProperty("_SolidAlphaFix"))
                    {
                        float sZWrite = m.HasProperty("_ZWrite") ? m.GetFloat("_ZWrite") : 1f;
                        float sMode = m.HasProperty("_SpecialMode") ? m.GetFloat("_SpecialMode") : 0f;
                        bool sEyeOverlay = sMode > 0.5f && sMode < 2.5f;
                        bool sEyeMat = sMode >= 2.5f && sMode < 3.5f;
                        bool sVeil = sMode >= 4.5f && sMode < 5.5f;
                        bool sAllow = !isGfl2 && !isTransparent && !isEyeBlendOverlay && !sEyeOverlay && !sVeil && !sEyeMat && sZWrite > 0.5f;
                        m.SetFloat("_SolidAlphaFix", sAllow ? 1f : 0f);
                        if (sAllow) diagSolidAlpha++;
                    }

                    // v20 验收诊断：仅统计最终仍处于激活态的已绑定材质
                    if (m.HasProperty("_ForceOpaqueAlpha") && m.GetFloat("_ForceOpaqueAlpha") > 0.5f) diagForceOpaque++;
                    if (m.HasProperty("_RampMode") && m.GetFloat("_RampMode") > 0.5f) diagRampMode++;
                    if (m.HasProperty("_FaceSdfMode") && m.GetFloat("_FaceSdfMode") > 0.5f) diagFaceSdf++;

                    // 防御性空贴图守护：若眼部 Additive/Multiply 叠加层缺失 _BaseMap，禁止默认白图将整个眼球漂白
                    if (m.HasProperty("_SpecialMode") && m.HasProperty("_BaseMap") && m.GetTexture("_BaseMap") == null)
                    {
                        float spMode = m.GetFloat("_SpecialMode");
                        if (spMode > 0.5f && spMode < 1.5f && m.HasProperty("_BaseColor"))
                        {
                            m.SetColor("_BaseColor", Color.black);
                        }
                        else if (spMode >= 1.5f && spMode < 2.5f && m.HasProperty("_BaseColor"))
                        {
                            m.SetColor("_BaseColor", Color.white);
                        }
                    }

                    if (manifest.rendering.outline != null)
                    {
                        float outlineWidth = manifest.rendering.outline.width;
                        float ovWidth = 0f;
                        bool hasExplicitOutline = matOverride?.floats != null &&
                            matOverride.floats.TryGetValue("_OutlineWidth", out ovWidth);
                        if (hasExplicitOutline)
                        {
                            outlineWidth = ovWidth;
                        }

                        bool enableOutline = manifest.rendering.outline.enabled && outlineWidth > 0f &&
                            (hasExplicitOutline || (!isTransparent && !forceNoOutline));

                        bool hasColorOverride = matOverride?.colors != null && matOverride.colors.ContainsKey("_OutlineColor");
                        if (!hasColorOverride && m.HasProperty("_OutlineColor") && TryToColor(manifest.rendering.outline.color, out Color outlineCol))
                        {
                            m.SetColor("_OutlineColor", outlineCol);
                        }

                        // v22.8 Tuner: capture the authored width/pass ONCE and let OutlineTuner apply
                        // the global switch + width multiplier (MM => no multiplicative drift).
                        OutlineTuner.RegisterBaseline(owner, m, enableOutline ? outlineWidth : 0f, enableOutline);
                    }
                }

                r.sharedMaterials = boundMats;
                owner.MarkRendererBound(r);
                diagBound++;
                if (diagFirstShader == null)
                    diagFirstShader = boundMats.Length > 0 && boundMats[0] != null && boundMats[0].shader != null
                        ? boundMats[0].shader.name : "<null>";
                if (diagSourceShader == null && sharedMats.Length > 0 && sharedMats[0] != null && sharedMats[0].shader != null)
                    diagSourceShader = sharedMats[0].shader.name;
            }

            // v22.8 Tuner: apply the global outline state and any per-character tights override
            // to this instance after binding (covers every renderer bound in this pass).
            AppearanceOverrides.ApplyToInstance(owner);

            Debug.Log($"[MaterialBinder] profile='{manifest.rendering.shaderProfile}' " +
                      $"target={(targetShader == null ? "<null>" : targetShader.name)} " +
                      $"renderers={renderers.Count} bound={diagBound} hiddenSkipped={diagHiddenSkipped} " +
                      $"srcShader='{diagSourceShader ?? "<none>"}' outShader='{diagFirstShader ?? "<none>"}' " +
                      $"srcNull={diagSrcNull} srcShaderNull={diagSrcShaderNull} " +
                      $"firstName='{diagFirstMatName ?? "<none>"}' overrideHit={diagOverrideHit} texApplied={diagTexApplied} " +
                      $"texUnique={textureCache.Count} texCompressed={diagCompressed} texDxtHit={diagCacheHit} texRoot='{texturesRoot}' " +
                      $"v20={{forceOpaque={diagForceOpaque},rampMode={diagRampMode},faceSdf={diagFaceSdf},solidAlpha={diagSolidAlpha}}}");
        }

        private static int ApplyMaterialOverrideProperties(
            Material m,
            PetManifest.MaterialOverride ov,
            string texturesRoot,
            Dictionary<string, Texture2D> textureCache,
            PetCharacterInstance owner,
            ref int diagCompressed,
            ref int diagCacheHit)
        {
            if (m == null || ov == null) return 0;
            int applied = 0;
            if (ov.textures != null && ov.textures.Count > 0)
            {
                applied += ApplyTextureDict(m, ov.textures, texturesRoot, textureCache, owner, ref diagCompressed, ref diagCacheHit);
            }
            if (ov.floats != null)
            {
                foreach (KeyValuePair<string, float> kv in ov.floats)
                {
                    if (m.HasProperty(kv.Key)) m.SetFloat(kv.Key, kv.Value);
                }
            }
            if (ov.colors != null)
            {
                foreach (KeyValuePair<string, float[]> kv in ov.colors)
                {
                    if (m.HasProperty(kv.Key) && TryToColor(kv.Value, out Color col))
                        m.SetColor(kv.Key, col);
                }
            }

            // v22.8 ZZZ：part-state 覆写同样展平 regionPalettes / tightsProfile / native mat id。
            ApplyZzzOverrides(m, ov);
            return applied;
        }

        /// <summary>
        /// v22.8 ZZZ：把 manifest 的结构化 ZZZ 扩展（regionPalettes / tightsProfile / skinMatId / hairMatId）
        /// 展平为 shader uniform。旧 shader/旧 manifest 没有这些属性或字段时全部 no-op；
        /// 仅写 m.HasProperty 命中的属性，不改变任何 owner 跟踪路径。
        /// </summary>
        private static void ApplyZzzOverrides(Material m, PetManifest.MaterialOverride ov)
        {
            if (m == null || ov == null) return;

            // native 材质 ID 独立于 regionPalettes：>=0 才写（-1 = 未提供）。
            if (ov.skinMatId >= 0 && m.HasProperty("_SkinMatId")) m.SetFloat("_SkinMatId", ov.skinMatId);
            if (ov.hairMatId >= 0 && m.HasProperty("_HairMatId")) m.SetFloat("_HairMatId", ov.hairMatId);

            // regionPalettes 必须恰好 5 项（index 0..4）才启用；颜色值是 LINEAR，不再次解码。
            if (ov.regionPalettes != null && ov.regionPalettes.Count == 5)
            {
                for (int i = 0; i < 5; i++)
                {
                    PetManifest.RegionPalette p = ov.regionPalettes[i];
                    if (p == null) continue;
                    string suffix = i.ToString();
                    if (TryToZzzColor(p.shadow, out Color shadow)) SetColorIfPresent(m, "_ShadowColor" + suffix, shadow);
                    if (TryToZzzColor(p.shallow, out Color shallow)) SetColorIfPresent(m, "_ShallowColor" + suffix, shallow);
                    if (TryToZzzColor(p.outline, out Color outline)) SetColorIfPresent(m, "_OutlineColor" + suffix, outline);
                    if (TryToZzzColor(p.specColor, out Color spec)) SetColorIfPresent(m, "_SpecColor" + suffix, spec);
                    if (TryToZzzColor(p.matcapColor, out Color matcap)) SetColorIfPresent(m, "_MatcapColor" + suffix, matcap);
                    if (p.smoothness.HasValue)
                    {
                        string smoothProp = i == 0 ? "_RegionSmoothness" : "_RegionSmoothness" + i;
                        if (m.HasProperty(smoothProp)) m.SetFloat(smoothProp, p.smoothness.Value);
                    }
                }
                if (m.HasProperty("_PaletteDecodeSrgb")) m.SetFloat("_PaletteDecodeSrgb", 0f);
                if (m.HasProperty("_RegionPaletteLinear")) m.SetFloat("_RegionPaletteLinear", 1f);
            }

            PetManifest.TightsProfile t = ov.tightsProfile;
            if (t != null)
            {
                ApplyTightsProfile(m, t);
            }

            // v22.9 ZZZ：仅对显式开启 _EyeThroughAlpha > 0 的眉眼材质启用 EyeThroughHair Pass，其余材质 0 DrawCall。
            if (m.shader != null && string.Equals(m.shader.name, ShaderProfileRegistry.ZzzToonShaderName, StringComparison.Ordinal))
            {
                bool enableEyeThrough = m.HasProperty("_EyeThroughAlpha") && m.GetFloat("_EyeThroughAlpha") > 0.001f;
                m.SetShaderPassEnabled("EyeThroughHair", enableEyeThrough);
            }
        }

        /// <summary>v22.8 Tuner: flatten a TightsProfile into the already-declared ZZZ shader uniforms.</summary>
        public static void ApplyTightsProfile(Material m, PetManifest.TightsProfile t)
        {
            if (m == null || t == null) return;
            if (m.HasProperty("_TightsEnabled")) m.SetFloat("_TightsEnabled", t.enabled ? 1f : 0f);
            for (int r = 0; r < 5; r++)
            {
                string regionProp = "_TightsRegion" + r;
                if (m.HasProperty(regionProp)) m.SetFloat(regionProp, t.regionIds != null && t.regionIds.Contains(r) ? 1f : 0f);
            }
            if (m.HasProperty("_TightsTransmitStrength")) m.SetFloat("_TightsTransmitStrength", t.transmitStrength);
            if (m.HasProperty("_TightsTransmitPower")) m.SetFloat("_TightsTransmitPower", t.transmitPower);
            if (TryToZzzColor(t.transmitColor, out Color transmitColor)) SetColorIfPresent(m, "_TightsTransmitColor", transmitColor);
            if (m.HasProperty("_TightsEdgeStrength")) m.SetFloat("_TightsEdgeStrength", t.edgeStrength);
            if (m.HasProperty("_TightsEdgePower")) m.SetFloat("_TightsEdgePower", t.edgePower);
            if (TryToZzzColor(t.edgeColor, out Color edgeColor)) SetColorIfPresent(m, "_TightsEdgeColor", edgeColor);
            if (m.HasProperty("_TightsSheenStrength")) m.SetFloat("_TightsSheenStrength", t.sheenStrength);
            if (TryToZzzColor(t.sheenColor, out Color sheenColor)) SetColorIfPresent(m, "_TightsSheenColor", sheenColor);
            if (m.HasProperty("_TightsSheenCenter")) m.SetFloat("_TightsSheenCenter", t.sheenCenter);
            if (m.HasProperty("_TightsSheenWidth")) m.SetFloat("_TightsSheenWidth", t.sheenWidth);
            if (m.HasProperty("_TightsBasePreserve")) m.SetFloat("_TightsBasePreserve", t.basePreserve);
        }

        /// <summary>
        /// v22.8 Tuner: find the manifest-authored tightsProfile for a runtime material using the
        /// same override-key semantics as the binder (exact, .001-suffix strip, renderer name, regex).
        /// </summary>
        public static PetManifest.TightsProfile FindTightsBaseline(PetManifest manifest, string matName, string rendererName)
        {
            Dictionary<string, PetManifest.MaterialOverride> overrides = manifest?.rendering?.materialOverrides;
            if (overrides == null || overrides.Count == 0) return null;
            PetManifest.MaterialOverride ov = FindMaterialOverride(overrides, matName, rendererName, CompileOverrideRegexes(overrides));
            return ov != null ? ov.tightsProfile : null;
        }

        private static void SetColorIfPresent(Material m, string propertyName, Color color)
        {
            if (m.HasProperty(propertyName)) m.SetColor(propertyName, color);
        }

        /// <summary>v22.8 ZZZ 调色板颜色：取前 3 个线性分量，alpha 恒为 1（额外长度字段忽略）。</summary>
        private static bool TryToZzzColor(float[] arr, out Color color)
        {
            color = Color.white;
            if (arr == null || arr.Length < 3) return false;
            color = new Color(arr[0], arr[1], arr[2], 1f);
            return true;
        }

        /// <summary>
        /// 运行期原地切换材质状态（如 ClukaySSR0103 干爽 / 涉水湿身 / 防晒涂油）：
        /// 先按 manifest 基础 materialOverrides 精准复位受管材质，再叠加当前激活 partGroup 选项上的材质覆写。
        /// 贴图经 owner.SharedTextureCache 复用，往返切换零内存泄漏、零重载。
        /// </summary>
        public static void ApplyPartMaterialStates(GameObject root, PetManifest manifest, PetCharacterInstance owner)
        {
            if (root == null || manifest?.rendering == null || owner == null) return;
            HashSet<string> managed = owner.GetManagedMaterialStateNames();
            if (managed == null || managed.Count == 0) return;

            Dictionary<string, PetManifest.MaterialOverride> activeStates = owner.GetActivePartMaterialOverrides();
            string texturesRoot = ResolveTexturesRoot(manifest);
            Dictionary<string, Texture2D> textureCache = owner.SharedTextureCache;
            int diagCompressed = 0;
            int diagCacheHit = 0;
            int updatedMats = 0;

            var baseOverrideRegexes = CompileOverrideRegexes(manifest.rendering.materialOverrides);
            var stateOverrideRegexes = CompileOverrideRegexes(activeStates);
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int rIdx = 0; rIdx < renderers.Length; rIdx++)
            {
                Renderer r = renderers[rIdx];
                if (r == null || !owner.IsRendererBound(r)) continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null) continue;
                    if (!managed.Contains(m.name)) continue;

                    PetManifest.MaterialOverride baseOv = FindMaterialOverride(manifest.rendering.materialOverrides, m.name, r.name, baseOverrideRegexes);
                    if (baseOv != null)
                    {
                        ApplyMaterialOverrideProperties(m, baseOv, texturesRoot, textureCache, owner, ref diagCompressed, ref diagCacheHit);
                    }
                    if (activeStates != null)
                    {
                        PetManifest.MaterialOverride stateOv = FindMaterialOverride(activeStates, m.name, r.name, stateOverrideRegexes);
                        if (stateOv != null)
                        {
                            ApplyMaterialOverrideProperties(m, stateOv, texturesRoot, textureCache, owner, ref diagCompressed, ref diagCacheHit);
                        }
                    }
                    updatedMats++;
                }
            }
            // Base/state overrides may have rewritten _OutlineWidth or tights uniforms; reassert
            // the user's live outline settings + per-character tights override after every part switch.
            AppearanceOverrides.ApplyToInstance(owner);
            Debug.Log($"[MaterialBinder] ApplyPartMaterialStates updatedMats={updatedMats} texCompressed={diagCompressed} texCacheHit={diagCacheHit}");
        }

        private static bool MatchesAnyAncestor(Transform t, Transform stopRoot, List<Regex> regexes)
        {
            if (t == null || regexes == null || regexes.Count == 0) return false;
            Transform cur = t.parent;
            while (cur != null && cur != stopRoot)
            {
                if (MatchesAny(cur.name, regexes)) return true;
                cur = cur.parent;
            }
            return false;
        }

        private static string ResolveTexturesRoot(PetManifest manifest)
        {
            if (manifest == null || string.IsNullOrEmpty(manifest.SourceDir)) return string.Empty;
            string rel = manifest.entry?.texturesDir;
            if (string.IsNullOrWhiteSpace(rel)) return manifest.SourceDir;
            return Path.IsPathRooted(rel) ? rel : Path.Combine(manifest.SourceDir, rel);
        }

        // v22.5 WS8: header format unchanged (still v4). Since _DetailMask left the aux path it is cached under its
        // own non-aux tag at native resolution; legacy *_lin_aux.dxt files for _DetailMask are simply ignored/orphaned.
        private const int DxtCacheMagic = 0x34545844; // "DXT4" cache header v4 (512px aux maps; _DetailMask native-res non-aux)
        private const int DxtHeaderBytes = 28;
        private const int MaxAuxTexDim = 512;

        private static int ApplyTextureDict(
            Material mat,
            Dictionary<string, string> dict,
            string texturesRoot,
            Dictionary<string, Texture2D> cache,
            PetCharacterInstance owner,
            ref int compressedCount,
            ref int cacheHitCount)
        {
            if (mat == null || dict == null || dict.Count == 0) return 0;
            int appliedCount = 0;

            foreach (KeyValuePair<string, string> kv in dict)
            {
                if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrEmpty(kv.Value)) continue;
                if (!mat.HasProperty(kv.Key)) continue;

                string fullPath = Path.IsPathRooted(kv.Value)
                    ? kv.Value
                    : (!string.IsNullOrEmpty(texturesRoot) ? Path.Combine(texturesRoot, kv.Value) : kv.Value);

                // v22.8 ZZZ / v22.10 Endfield / v22.11 WuWa：独立 shader 的原生槽位色彩空间与压缩规则完全隔离，其他 shader 保持旧行为不变。
                bool isZzz = mat.shader != null && string.Equals(mat.shader.name, ShaderProfileRegistry.ZzzToonShaderName, StringComparison.Ordinal);
                bool isEndfield = mat.shader != null && string.Equals(mat.shader.name, ShaderProfileRegistry.EndfieldToonShaderName, StringComparison.Ordinal);
                bool isWuWa = mat.shader != null && string.Equals(mat.shader.name, ShaderProfileRegistry.WuWaToonShaderName, StringComparison.Ordinal);
                bool isSnowbreak = mat.shader != null && string.Equals(mat.shader.name, ShaderProfileRegistry.SnowbreakToonShaderName, StringComparison.Ordinal);
                bool isScsp = mat.shader != null && string.Equals(mat.shader.name, ShaderProfileRegistry.ScspToonShaderName, StringComparison.Ordinal);
                bool isRegionMap = kv.Key == "_RegionMap";
                bool isLut = kv.Key == "_RampMap" || isRegionMap || kv.Key == "_ShadowLutTex";
                bool linear = isLut || kv.Key == "_BumpMap" || kv.Key == "_MaskMap" || kv.Key == "_DetailMask" || kv.Key == "_BlendTex"
                    || kv.Key == "_MatcapNormalTex" || kv.Key == "_DetailNormalRM";
                // _RampMap/_RegionMap/_ShadowLutTex 是 raw LUT：禁止块压缩与 Mipmap，强制 Linear + Clamp。
                // 其中 _RegionMap 是离散 5 区阈值 ID 图，必须 Point 采样防区域边界串桶；另两张保持 Bilinear。
                bool allowCompress = !isLut;
                // _BumpMap (.rg)、_MaskMap (.rgb) 以及只用 .rg 的 _MatcapNormalTex/_DetailNormalRM
                // 不使用 Alpha 且在桌宠窗口下 512px 已足够，剥离冗余 Alpha 转 DXT1 降显存与工作集（P4/R4）。
                // v22.5 WS8: _DetailMask is intentionally NOT in this set anymore. It now carries per-pixel
                // leg/stocking coverage masks (Endfield 2048x2048 t_v224_tightsleg_*, Clukay/GFL2 cloth dtmask) where
                // the forced 512px box downsample + RGB24/DXT1 alpha strip destroyed mask edges and amplified DXT
                // block noise. It is loaded at NATIVE resolution with its alpha kept: StripDummyOpaqueAlpha converts
                // it to DXT1 only when every texel is proven opaque; otherwise it stays RGBA -> DXT5 (full res).
                // _RegionMap (ZZZ 5-region 1024x1024 discrete ID map) stays outside this path unchanged:
                // isLut => uncompressed, linear, Point, no mips, native resolution.
                bool stripAlphaAndCapAux = kv.Key == "_BumpMap" || kv.Key == "_MaskMap"
                    || kv.Key == "_MatcapNormalTex" || kv.Key == "_DetailNormalRM";
                if (isZzz)
                {
                    // DESIGN_CONTRACT「ZZZ native texture slots」：仅 ZZZ shader 的槽位语义覆盖。
                    switch (kv.Key)
                    {
                        case "_MatcapMask": // A (_OtherDataTex2)：LINEAR；native 分辨率（不进 aux 512 上限），可压缩。
                            linear = true;
                            allowCompress = true;
                            stripAlphaAndCapAux = false;
                            break;
                        case "_TransitionTex": // X：LINEAR。
                            linear = true;
                            break;
                        case "_MatcapTex": // C：ZZZ 语义下为数据，LINEAR（旧 shader 仍走原 sRGB 路径）。
                            linear = true;
                            break;
                        case "_EyeColorMap": // E：16x16 sRGB 颜色查找表；不压缩。
                            linear = false;
                            allowCompress = false;
                            break;
                        case "_HairSpecTex": // 原生头发高光图：LINEAR，可压缩。
                            linear = true;
                            allowCompress = true;
                            break;
                        // _BlendTex 基线已 linear；_BumpMap/_RegionMap 既有特殊处理保持不变。
                    }
                }
                else if (isEndfield)
                {
                    // v22.10 Endfield 独立 shader 原生槽位语义（保留 _ParamMap 与 _HairSplitNormalMap 完整 RGBA 通道，禁止剥离 Alpha）。
                    switch (kv.Key)
                    {
                        case "_ParamMap":           // *_p.png / *_m.png: RGBA (R=Metal, G=Spec/Aniso, B=AO, A=Smoothness) -> Linear, full RGBA!
                        case "_HairSplitNormalMap": // *_hn.png: RGBA (RG=strand normal, BA=macro aniso normal) -> Linear, full RGBA!
                        case "_FaceSdfMap":         // *_sdf.png: RG face SDF -> Linear, full res!
                        case "_FaceMaskMap":        // *_cm_m.png: RGBA face rim/blend mask -> Linear, full RGBA!
                        case "_HairlineMask":       // *_hairline_*_m.png: strand breakup -> Linear!
                        case "_TightsMask":         // t_v224_tightsleg_*.png: native-res leg mask -> Linear!
                            linear = true;
                            allowCompress = true;
                            stripAlphaAndCapAux = false;
                            isLut = false;
                            break;
                        case "_SpecRampMap":        // *_rs.png: 256x256 / 256x1 sRGB Specular Color Ramp LUT -> Clamp, Bilinear, uncompressed!
                            linear = false;
                            allowCompress = false;
                            stripAlphaAndCapAux = false;
                            isLut = true;
                            break;
                        case "_EyeMatcapMap":       // t_actor_common_matcap_*_d.png: 256x256 sRGB RGBA Eye MatCap -> Clamp, uncompressed, keep RGBA!
                            linear = false;
                            allowCompress = false;
                            stripAlphaAndCapAux = false;
                            isLut = true;
                            break;
                        case "_FaceHlMap":
                        case "_EmissionMap":
                            linear = false;
                            allowCompress = true;
                            stripAlphaAndCapAux = false;
                            break;
                    }
                }
                else if (isWuWa)
                {
                    // v22.11 WuWa 独立 shader 原生槽位语义：保留 _BumpMap (*_N: RG=Normal, B=Metallic, A=Roughness)
                    // 完整 RGBA 与原生分辨率，禁止剥离 Alpha 导致粗糙度丢失；其余 _HM / _ID / _FTM / _EM / _HN 强制 Linear。
                    switch (kv.Key)
                    {
                        case "_BumpMap":
                        case "_HairUvMap":
                        case "_HairMaskMap":
                        case "_TypeMaskMap":
                        case "_EyeMaskMap":
                        case "_NoiseMaskMap":
                            linear = true;
                            allowCompress = true;
                            stripAlphaAndCapAux = false;
                            isLut = false;
                            break;
                        case "_RampMap":
                            linear = false;
                            allowCompress = false;
                            stripAlphaAndCapAux = false;
                            isLut = true;
                            break;
                        case "_EmissionMap":
                            linear = false;
                            allowCompress = true;
                            stripAlphaAndCapAux = false;
                            break;
                    }
                }
                else if (isSnowbreak)
                {
                    // v22.14 Snowbreak 独立 shader 原生槽位语义：
                    // _IDMap (*_a) 强制 Linear + Point + Clamp + 无压缩，彻底消除 4x4 MatCap 索引插值错格伪影；
                    // _RampMap (256x6) 与 _MatCapMap (512x512 4x4) 保持 sRGB + Bilinear + Clamp + 无压缩；
                    // _NormalMap (*_n) / _MaterialMap (*_r) / _HairHighlightMap 保持原生分辨率 Linear。
                    switch (kv.Key)
                    {
                        case "_NormalMap":
                        case "_MaterialMap":
                        case "_HairHighlightMap":
                            linear = true;
                            allowCompress = true;
                            stripAlphaAndCapAux = false;
                            isLut = false;
                            break;
                        case "_IDMap":
                            linear = true;
                            allowCompress = false;
                            stripAlphaAndCapAux = false;
                            isLut = true;
                            isRegionMap = true;
                            break;
                        case "_RampMap":
                        case "_MatCapMap":
                            linear = false;
                            allowCompress = false;
                            stripAlphaAndCapAux = false;
                            isLut = true;
                            isRegionMap = false;
                            break;
                    }
                }
                else if (isScsp)
                {
                    // v22.15 SCSP 独立 shader 原生槽位色彩空间与通道保护：
                    // _ShadeMap: Eye 家族绑 *_eye_col (sRGB RGBA 无压缩保圆边)；Hair 绑 Hair_RingMask (Linear 无压缩保 Alpha)；Face/Dress 绑 face_sd/bs_b (Linear 无压缩)。
                    // _SpecMap: Eye 绑 *_eye_high (sRGB RGBA 无压缩保星星眼 Alpha)；Dress/Hair 绑 SPmap/Rnoise (Linear 原生分辨率保 RGB 亮片通道)。
                    // _RimMaskMap: face_Rmask/Skirt_Rmask/Rmask/eye_plx (Linear 原生分辨率保完整通道)。
                    // _RimFalloffMap: FO_RIM1/2 1D LUT (Linear Clamp 无压缩)。
                    string valLower = kv.Value.ToLowerInvariant();
                    switch (kv.Key)
                    {
                        case "_ShadeMap":
                            bool isEyeIris = valLower.Contains("_eye_col");
                            linear = !isEyeIris;
                            allowCompress = false;
                            stripAlphaAndCapAux = false;
                            isLut = !isEyeIris;
                            isRegionMap = false;
                            break;
                        case "_SpecMap":
                            bool isEyeHigh = valLower.Contains("_eye_high");
                            linear = !isEyeHigh;
                            allowCompress = !isEyeHigh;
                            stripAlphaAndCapAux = false;
                            isLut = isEyeHigh;
                            isRegionMap = false;
                            break;
                        case "_RimMaskMap":
                        case "_OutlineMaskMap":
                        case "_NormalMap":
                            linear = true;
                            allowCompress = true;
                            stripAlphaAndCapAux = false;
                            isLut = false;
                            isRegionMap = false;
                            break;
                        case "_RimFalloffMap":
                            linear = true;
                            allowCompress = false;
                            stripAlphaAndCapAux = false;
                            isLut = true;
                            isRegionMap = false;
                            break;
                    }
                }
                Texture2D tex = LoadTextureCached(fullPath, cache, owner, linear, allowCompress, stripAlphaAndCapAux, isLut, isRegionMap, ref compressedCount, ref cacheHitCount);
                if (tex != null)
                {
                    mat.SetTexture(kv.Key, tex);
                    appliedCount++;
                }
            }
            return appliedCount;
        }

        private static string GetDxtCachePath(string fullPath, bool linear, bool stripAlphaAndCapAux)
        {
            string dir = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(dir)) return null;
            string stem = Path.GetFileNameWithoutExtension(fullPath);
            string tag = (linear ? "_lin" : "_srgb") + (stripAlphaAndCapAux ? "_aux" : "");
            return Path.Combine(dir, ".dxtcache", stem + tag + ".dxt");
        }

        private static Texture2D TryLoadDxtCache(string cachePath, long srcTicks, bool linear, string texName)
        {
            if (string.IsNullOrEmpty(cachePath) || !File.Exists(cachePath)) return null;
            Texture2D tex = null;
            try
            {
                using (var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length <= DxtHeaderBytes) return null;
                    using (var br = new BinaryReader(fs))
                    {
                        int magic = br.ReadInt32();
                        int width = br.ReadInt32();
                        int height = br.ReadInt32();
                        int fmtInt = br.ReadInt32();
                        int mipCount = br.ReadInt32();
                        long cachedTicks = br.ReadInt64();
                        if (magic != DxtCacheMagic || cachedTicks != srcTicks) return null;
                        if (width < 4 || height < 4 || mipCount < 1 || mipCount > 16) return null;
                        TextureFormat fmt = (TextureFormat)fmtInt;
                        if (fmt != TextureFormat.DXT1 && fmt != TextureFormat.DXT5) return null;

                        int rawLen = (int)(fs.Length - DxtHeaderBytes);
                        byte[] raw = br.ReadBytes(rawLen);
                        if (raw.Length != rawLen) return null;

                        tex = new Texture2D(width, height, fmt, mipCount, linear) { name = texName };
                        tex.LoadRawTextureData(raw);
                        tex.filterMode = FilterMode.Trilinear;
                        tex.anisoLevel = 8;
                        tex.Apply(false, true);
                        return tex;
                    }
                }
            }
            catch
            {
                if (tex != null) UnityEngine.Object.Destroy(tex);
                return null;
            }
        }

        private static void TrySaveDxtCache(string cachePath, Texture2D tex, long srcTicks)
        {
            if (string.IsNullOrEmpty(cachePath) || tex == null) return;
            if (tex.format != TextureFormat.DXT1 && tex.format != TextureFormat.DXT5) return;
            try
            {
                string dir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                byte[] raw = tex.GetRawTextureData();
                if (raw == null || raw.Length == 0) return;
                string tmpPath = cachePath + ".tmp";
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(DxtCacheMagic);
                    bw.Write(tex.width);
                    bw.Write(tex.height);
                    bw.Write((int)tex.format);
                    bw.Write(tex.mipmapCount);
                    bw.Write(srcTicks);
                    bw.Write(raw);
                }
                if (File.Exists(cachePath)) File.Delete(cachePath);
                File.Move(tmpPath, cachePath);
            }
            catch
            {
                // 磁盘只读或并发写失败时静默跳过缓存写盘，不影响当次渲染
            }
        }

        /// <summary>
        /// 将不含有效 Alpha 的辅助贴图（_BumpMap / _MaskMap / _MatcapNormalTex / _DetailNormalRM）剥离冗余 Alpha 转为 RGB24
        /// （后续可压为 DXT1 减半体积），并在宽高超过 maxDim（512）时做 2x2 盒式下采样，消除 2K 法线/RMO 贴图带来的 D3D11 内存膨胀。
        /// v22.5: _DetailMask no longer enters this path (high-res stocking/leg masks keep native size + alpha).
        /// </summary>
        private static Texture2D ConvertAuxToRgb24AndCap(Texture2D src, int maxDim, bool linear, string texName)
        {
            int sw = src.width;
            int sh = src.height;
            int tw = sw;
            int th = sh;
            while (tw > maxDim || th > maxDim)
            {
                tw = Math.Max(4, tw >> 1);
                th = Math.Max(4, th >> 1);
            }
            bool needResize = tw != sw || th != sh;
            bool needStripAlpha = src.format != TextureFormat.RGB24;
            if (!needResize && !needStripAlpha) return src;

            Color32[] spx = src.GetPixels32();
            var dst = new Texture2D(tw, th, TextureFormat.RGB24, true, linear) { name = texName };
            if (!needResize)
            {
                dst.SetPixels32(spx);
            }
            else
            {
                int stepX = Math.Max(1, sw / tw);
                int stepY = Math.Max(1, sh / th);
                int area = stepX * stepY;
                var dpx = new Color32[tw * th];
                for (int y = 0; y < th; y++)
                {
                    int sy0 = y * stepY;
                    int dstRow = y * tw;
                    for (int x = 0; x < tw; x++)
                    {
                        int sx0 = x * stepX;
                        int r = 0, g = 0, b = 0;
                        for (int dy = 0; dy < stepY; dy++)
                        {
                            int srcRow = (sy0 + dy) * sw + sx0;
                            for (int dx = 0; dx < stepX; dx++)
                            {
                                Color32 c = spx[srcRow + dx];
                                r += c.r; g += c.g; b += c.b;
                            }
                        }
                        dpx[dstRow + x] = new Color32((byte)(r / area), (byte)(g / area), (byte)(b / area), 255);
                    }
                }
                dst.SetPixels32(dpx);
            }
            dst.filterMode = FilterMode.Trilinear;
            dst.anisoLevel = 8;
            dst.Apply(true, false);
            UnityEngine.Object.Destroy(src);
            return dst;
        }

        /// <summary>若 RGBA32 贴图所有像素 Alpha 均为 255（导出器附带的哑通道），剥离为 RGB24 以压缩成体积减半的 DXT1。</summary>
        private static Texture2D StripDummyOpaqueAlpha(Texture2D src, bool linear, string texName)
        {
            if (src == null || src.format == TextureFormat.RGB24) return src;
            Color32[] px = src.GetPixels32();
            for (int i = 0; i < px.Length; i++)
            {
                if (px[i].a < 254) return src;
            }
            var dst = new Texture2D(src.width, src.height, TextureFormat.RGB24, true, linear) { name = texName };
            dst.SetPixels32(px);
            dst.filterMode = FilterMode.Trilinear;
            dst.anisoLevel = 8;
            dst.Apply(true, false);
            UnityEngine.Object.Destroy(src);
            return dst;
        }

        private static Texture2D LoadTextureCached(
            string fullPath,
            Dictionary<string, Texture2D> cache,
            PetCharacterInstance owner,
            bool linear,
            bool allowCompress,
            bool stripAlphaAndCapAux,
            bool isLut,
            bool pointFilter,
            ref int compressedCount,
            ref int cacheHitCount)
        {
            string cacheKey = (linear ? "linear:" : "srgb:") + (isLut ? "lut:" : "") + (pointFilter ? "point:" : "") + (allowCompress ? "bc:" : "raw:") + (stripAlphaAndCapAux ? "aux:" : "") + fullPath;
            if (string.IsNullOrEmpty(fullPath)) return null;
            if (cache.TryGetValue(cacheKey, out Texture2D existing)) return existing;
            if (!File.Exists(fullPath)) return null;

            string texName = Path.GetFileNameWithoutExtension(fullPath);
            long srcTicks = File.GetLastWriteTimeUtc(fullPath).Ticks;
            string dxtPath = allowCompress ? GetDxtCachePath(fullPath, linear, stripAlphaAndCapAux) : null;

            // 快路径：直接 LoadRawTextureData 载入已压缩 DXT1/DXT5，彻底绕过 LoadImage 的未压缩 RGBA32 D3D11 暂存膨胀
            if (allowCompress && !string.IsNullOrEmpty(dxtPath))
            {
                Texture2D cachedTex = TryLoadDxtCache(dxtPath, srcTicks, linear, texName);
                if (cachedTex != null)
                {
                    owner.TrackAsset(cachedTex);
                    cache[cacheKey] = cachedTex;
                    compressedCount++;
                    cacheHitCount++;
                    return cachedTex;
                }
            }

            Texture2D tex = null;
            try
            {
                byte[] bytes = File.ReadAllBytes(fullPath);
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, !isLut, linear)
                {
                    name = texName,
                };
                if (!tex.LoadImage(bytes, false))
                {
                    UnityEngine.Object.Destroy(tex);
                    tex = null;
                    return null;
                }
                if (isLut)
                {
                    tex.filterMode = pointFilter ? FilterMode.Point : FilterMode.Bilinear;
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.anisoLevel = 1;
                }
                else
                {
                    tex.filterMode = FilterMode.Trilinear;
                    tex.anisoLevel = 8;
                }

                if (stripAlphaAndCapAux)
                {
                    tex = ConvertAuxToRgb24AndCap(tex, MaxAuxTexDim, linear, texName);
                }
                else if (allowCompress && tex.width >= 64 && tex.height >= 64 && (tex.width & 3) == 0 && (tex.height & 3) == 0)
                {
                    tex = StripDummyOpaqueAlpha(tex, linear, texName);
                }

                // 首次加载未命中 .dxtcache：LoadImage/Apply 已生成完整 Mipmap，直接 Compress(false) 后落盘缓存并释放 CPU 副本
                bool canCompress = allowCompress
                    && tex.width >= 64 && tex.height >= 64
                    && (tex.width & 3) == 0 && (tex.height & 3) == 0;
                if (canCompress)
                {
                    tex.Compress(false);
                    TrySaveDxtCache(dxtPath, tex, srcTicks);
                    tex.Apply(false, true);
                    compressedCount++;
                }
                else
                {
                    tex.Apply(!isLut, true);
                }

                owner.TrackAsset(tex);
                cache[cacheKey] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                // LoadImage 抛异常时贴图尚未登记到 owner，必须在此就地销毁，否则泄漏一张 2x2+CPU 副本。
                if (tex != null)
                {
                    UnityEngine.Object.Destroy(tex);
                    tex = null;
                }
                Debug.LogWarning($"[MaterialBinder] Failed to load texture '{fullPath}': {ex.Message}");
                return null;
            }
        }

        private static readonly char[] RegexMetaChars = new[] { '^', '$', '*', '+', '?', '(', ')', '[', ']', '{', '}', '|', '\\' };

        private static List<KeyValuePair<Regex, PetManifest.MaterialOverride>> CompileOverrideRegexes(
            Dictionary<string, PetManifest.MaterialOverride> overrides)
        {
            if (overrides == null || overrides.Count == 0) return null;
            List<KeyValuePair<Regex, PetManifest.MaterialOverride>> list = null;
            foreach (KeyValuePair<string, PetManifest.MaterialOverride> kv in overrides)
            {
                if (string.IsNullOrEmpty(kv.Key) || kv.Key.IndexOfAny(RegexMetaChars) < 0) continue;
                try
                {
                    var re = new Regex(kv.Key, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (list == null) list = new List<KeyValuePair<Regex, PetManifest.MaterialOverride>>();
                    list.Add(new KeyValuePair<Regex, PetManifest.MaterialOverride>(re, kv.Value));
                }
                catch (ArgumentException)
                {
                    // 非正则键名忽略
                }
            }
            return list;
        }

        private static PetManifest.MaterialOverride FindMaterialOverride(
            Dictionary<string, PetManifest.MaterialOverride> overrides,
            string matName,
            string rendererName,
            List<KeyValuePair<Regex, PetManifest.MaterialOverride>> compiledRegexes = null)
        {
            if (overrides == null || overrides.Count == 0) return null;
            if (!string.IsNullOrEmpty(matName) && overrides.TryGetValue(matName, out PetManifest.MaterialOverride exact))
                return exact;
            // 兼容 Blender 导出生成的 .001 / .002 材质副本后缀（如 c_Koleda_slg_faceuber.001）
            if (!string.IsNullOrEmpty(matName))
            {
                int dot = matName.LastIndexOf('.');
                if (dot > 0 && dot < matName.Length - 1)
                {
                    string stripped = matName.Substring(0, dot);
                    if (overrides.TryGetValue(stripped, out PetManifest.MaterialOverride strippedHit))
                        return strippedHit;
                }
            }
            if (!string.IsNullOrEmpty(rendererName) && overrides.TryGetValue(rendererName, out PetManifest.MaterialOverride rExact))
                return rExact;

            if (compiledRegexes != null)
            {
                for (int i = 0; i < compiledRegexes.Count; i++)
                {
                    Regex re = compiledRegexes[i].Key;
                    if ((!string.IsNullOrEmpty(matName) && re.IsMatch(matName)) ||
                        (!string.IsNullOrEmpty(rendererName) && re.IsMatch(rendererName)))
                    {
                        return compiledRegexes[i].Value;
                    }
                }
            }
            return null;
        }

        private static bool TryToColor(float[] arr, out Color color)
        {
            color = Color.white;
            if (arr == null || arr.Length < 3) return false;
            float a = arr.Length >= 4 ? arr[3] : 1f;
            color = new Color(arr[0], arr[1], arr[2], a);
            return true;
        }

        private static List<Regex> CompilePatterns(List<string> patterns)
        {
            var list = new List<Regex>();
            if (patterns == null) return list;

            for (int i = 0; i < patterns.Count; i++)
            {
                string pat = patterns[i];
                if (string.IsNullOrEmpty(pat)) continue;
                try
                {
                    list.Add(new Regex(pat, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                }
                catch (ArgumentException ex)
                {
                    Debug.LogWarning($"[MaterialBinder] Invalid regex pattern '{pat}' skipped: {ex.Message}");
                }
            }
            return list;
        }

        private static bool MatchesAny(string input, List<Regex> regexes)
        {
            if (string.IsNullOrEmpty(input) || regexes == null) return false;
            for (int i = 0; i < regexes.Count; i++)
                if (regexes[i].IsMatch(input)) return true;
            return false;
        }
    }
}
