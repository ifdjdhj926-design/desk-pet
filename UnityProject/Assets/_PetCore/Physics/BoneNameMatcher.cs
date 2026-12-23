using System.Text.RegularExpressions;

namespace DeskPet.Physics
{
    /// <summary>
    /// 跨引擎骨骼命名匹配器（T2.1）。
    /// 覆盖 UE（鸣潮 / 尘白 / 终末地）、Unity（少前 2 / 绝区零）、AdvancedSkeleton（GFL2）
    /// 以及 Humanoid/VRM 标准骨骼命名（Mixamo / VRoid / Unity HumanBodyBones 默认名）。
    /// <para>
    /// 所有正则均以 <c>$</c> 锚定骨骼短名，前缀组 <c>(^|[_.:])</c> 允许
    /// “Bip001 L Thigh”“mixamorig:LeftUpLeg”“J_Bip_L_UpperLeg” 这类带命名空间/前缀的名字；
    /// 3ds Max Biped 同时存在 <c>Bip001</c> 与 <c>Bip01</c> 两代前缀，统一按 <c>Bip0?01</c> 处理。
    /// </para>
    /// </summary>
    public static class BoneNameMatcher
    {
        // 3ds Max Biped 两代前缀（Bip001 = 5 位，Bip01 = 4 位）统一写法。
        private const string Biped = @"Bip0?01";

        public static readonly Regex PelvisRe = new Regex(
            @"(^|[_\.:])(Pelvis|Pelvis_M|Hip_M|Hips|" + Biped + @"[ _]?Pelvis|J_Bip_C_Hips|mixamorig:Hips)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// 弱骨盆候选（AdvancedSkeleton / GFL2 的 Root_M）：部分骨架把 Root_M 放在原点根骨位置，
        /// 因此只在找不到 Pelvis/Hips 时才兜底，且胶囊球心优先用双大腿中点校正。
        /// </summary>
        public static readonly Regex PelvisFallbackRe = new Regex(
            @"(^|[_\.:])(Root_M|Root_Hips)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex SpineRe = new Regex(
            @"(^|[_\.:])(Spine_?0?[23]|Chest|Chest_M|UpperChest|" + Biped + @"[ _]?Spine2|J_Bip_C_Chest)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex NeckRe = new Regex(
            @"(^|[_\.:])(Neck|Neck_M|" + Biped + @"[ _]?Neck|J_Bip_C_Neck|mixamorig:Neck)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex HeadRe = new Regex(
            @"(^|[_\.:])(Head|Head_M|" + Biped + @"[ _]?Head|J_Bip_C_Head|mixamorig:Head)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex ThighLRe = new Regex(
            @"(^|[_\.:])(Thigh_L|Thigh_L_M|UpperLeg_L|Hip_L|LeftUpLeg|LeftUpperLeg|LeftThigh|" + Biped + @"[ _]?L[ _]?Thigh|J_Bip_L_UpperLeg|L_Thigh|Thigh\.L)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex ThighRRe = new Regex(
            @"(^|[_\.:])(Thigh_R|Thigh_R_M|UpperLeg_R|Hip_R|RightUpLeg|RightUpperLeg|RightThigh|" + Biped + @"[ _]?R[ _]?Thigh|J_Bip_R_UpperLeg|R_Thigh|Thigh\.R)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex CalfLRe = new Regex(
            @"(^|[_\.:])(Calf_L|Calf_L_M|LowerLeg_L|Knee_L|LeftLeg|LeftLowerLeg|LeftCalf|Shin_L|" + Biped + @"[ _]?L[ _]?Calf|J_Bip_L_LowerLeg|L_Calf|Calf\.L)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex CalfRRe = new Regex(
            @"(^|[_\.:])(Calf_R|Calf_R_M|LowerLeg_R|Knee_R|RightLeg|RightLowerLeg|RightCalf|Shin_R|" + Biped + @"[ _]?R[ _]?Calf|J_Bip_R_LowerLeg|R_Calf|Calf\.R)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex FootLRe = new Regex(
            @"(^|[_\.:])(Foot_L|Foot_L_M|Ankle_L|LeftFoot|" + Biped + @"[ _]?L[ _]?Foot|J_Bip_L_Foot|L_Foot|Foot\.L)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex FootRRe = new Regex(
            @"(^|[_\.:])(Foot_R|Foot_R_M|Ankle_R|RightFoot|" + Biped + @"[ _]?R[ _]?Foot|J_Bip_R_Foot|R_Foot|Foot\.R)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // 手臂只匹配 UpperArm 命名（不把 Clavicle/Shoulder 当上臂：肩甲骨在层级里先于上臂骨，
        // 若命中会导致胶囊从锁骨一路拉到小臂）；AdvancedSkeleton 的上臂名为 Arm_L/R，单独列出。
        public static readonly Regex UpperArmLRe = new Regex(
            @"(^|[_\.:])(UpperArm_L|UpperArm_L_M|Arm_L|LeftArm|LeftUpperArm|" + Biped + @"[ _]?L[ _]?UpperArm|J_Bip_L_UpperArm|L_UpperArm|UpperArm\.L|Arm\.L)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex UpperArmRRe = new Regex(
            @"(^|[_\.:])(UpperArm_R|UpperArm_R_M|Arm_R|RightArm|RightUpperArm|" + Biped + @"[ _]?R[ _]?UpperArm|J_Bip_R_UpperArm|R_UpperArm|UpperArm\.R|Arm\.R)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// AdvancedSkeleton（GFL2 等）的上臂骨命名为 Shoulder_L/R（锁骨另名为 Scapula_L/R）；
        /// 仅在标准 UpperArm 未命中时作为兜底，不干扰 Mixamo/Biped 的 Shoulder=锁骨 骨架。
        /// </summary>
        public static readonly Regex UpperArmLFallbackRe = new Regex(
            @"(^|[_\.:])(Shoulder_L|Shoulder\.L)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex UpperArmRFallbackRe = new Regex(
            @"(^|[_\.:])(Shoulder_R|Shoulder\.R)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex ForearmLRe = new Regex(
            @"(^|[_\.:])(LowerArm_L|LowerArm_L_M|Forearm_L|ForeArm_L|Elbow_L|LeftForeArm|LeftLowerArm|" + Biped + @"[ _]?L[ _]?Forearm|J_Bip_L_LowerArm|L_Forearm|LowerArm\.L)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex ForearmRRe = new Regex(
            @"(^|[_\.:])(LowerArm_R|LowerArm_R_M|Forearm_R|ForeArm_R|Elbow_R|RightForeArm|RightLowerArm|" + Biped + @"[ _]?R[ _]?Forearm|J_Bip_R_LowerArm|R_Forearm|LowerArm\.R)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // v22.4 WuWa forearm/cuff capsule far endpoint (Bip001LHand / Bip001RHand are compact UE names).
        public static readonly Regex HandLRe = new Regex(
            @"(^|[_\.:])(Hand_L|Hand_L_M|Hand|LeftHand|" + Biped + @"[ _]?L[ _]?Hand|J_Bip_L_Hand|L_Hand|Hand\.L)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        public static readonly Regex HandRRe = new Regex(
            @"(^|[_\.:])(Hand_R|Hand_R_M|RightHand|" + Biped + @"[ _]?R[ _]?Hand|J_Bip_R_Hand|R_Hand|Hand\.R)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}