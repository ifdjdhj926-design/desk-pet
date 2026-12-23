using System;
using System.Collections.Generic;
using DeskPet.Loaders;

namespace DeskPet.Animation
{
    /// <summary>
    /// Engine v21 — 点击互动动作轮换：点击桌宠时，从当前 manifest.animation.actions 中挑选
    /// 默认待机以外的互动动作（Tap / Interact / Idle2 / Wave / Happy 等）播放一次，播完由
    /// PlayableAnimDriver 的 returnToIdle 逻辑用 ReturnFadeSec 平滑淡回 defaultIdle。
    /// <para>
    /// 候选来源：若任一 action 带 trigger:"interaction"，只用这些显式标记的动作；
    /// 否则回退为所有 clip 能在驱动里解析、且不等于 animation.defaultIdle 的动作
    /// （空字符串/trigger:"none" 的动作在回退模式被排除）。action 的 loop 在点击时强制按
    /// one-shot 播放（Idle2 / Excited 这类 loop 动作也先播一个周期再淡回 Idle）。
    /// </para>
    /// <para>GFL2 的点击分区逻辑在 PetInteractionController 中保持原样，不会走本控制器。</para>
    /// <para>v22.5：本类只负责「自动触发/点击回退」候选。动作菜单可见性由 hiddenInMenu 独立控制
    /// （IsVisibleInMenu），与 trigger 解耦：trigger:"none" 仅不进自动触发池，仍可出现在菜单中手动点播；
    /// 需要从菜单隐藏的躺姿待机等动作使用 hiddenInMenu:true，而不是依赖 trigger 过滤。</para>
    /// </summary>
    public sealed class InteractionMotionController : IDisposable
    {
        public const float EnterFadeSec = 0.18f;
        public const float ReturnFadeSec = 0.25f;
        public const string InteractionTrigger = "interaction";

        private sealed class Entry
        {
            public string ActionId;
            public string Clip;
            public bool Loop;
        }

        private readonly PetManifest _manifest;
        private readonly PlayableAnimDriver _driver;
        private readonly List<Entry> _entries = new List<Entry>();
        private int _cursor;
        private int _triggerCount;
        private string _lastActionId = "";
        private string _lastClip = "";

        public int Count => _entries.Count;
        public int TriggerCount => _triggerCount;
        public string LastTriggeredActionId => _lastActionId;
        public string LastTriggeredClip => _lastClip;

        private InteractionMotionController(PetManifest manifest, PlayableAnimDriver driver)
        {
            _manifest = manifest;
            _driver = driver;
            _driver.ReturnFadeSec = ReturnFadeSec;
        }

        /// <summary>创建并构建候选队列。manifest / driver 缺失时返回 null（调用方按"无互动"处理）。</summary>
        public static InteractionMotionController Create(PetManifest manifest, PlayableAnimDriver driver)
        {
            if (manifest == null || driver == null) return null;
            var controller = new InteractionMotionController(manifest, driver);
            controller.Build();
            return controller;
        }

        /// <summary>按 action id 查 manifest（大小写无关，忽略首尾空白）；找不到返回 null。</summary>
        public static PetManifest.ActionEntry FindAction(PetManifest manifest, string actionId)
        {
            var actions = manifest?.animation?.actions;
            if (actions == null || string.IsNullOrWhiteSpace(actionId)) return null;
            string key = actionId.Trim();
            for (int i = 0; i < actions.Count; i++)
            {
                PetManifest.ActionEntry a = actions[i];
                if (a != null && string.Equals(a.id, key, StringComparison.OrdinalIgnoreCase)) return a;
            }
            return null;
        }

        private void Build()
        {
            _entries.Clear();
            _cursor = 0;
            var actions = _manifest?.animation?.actions;
            if (actions == null) return;

            string defaultIdle = _manifest.animation != null ? (_manifest.animation.defaultIdle ?? "") : "";

            bool anyExplicit = false;
            for (int i = 0; i < actions.Count; i++)
            {
                PetManifest.ActionEntry a = actions[i];
                if (a != null && IsInteractionTrigger(a.trigger)) { anyExplicit = true; break; }
            }

            for (int i = 0; i < actions.Count; i++)
            {
                PetManifest.ActionEntry a = actions[i];
                if (a == null || string.IsNullOrWhiteSpace(a.id)) continue;

                bool explicitInteraction = IsInteractionTrigger(a.trigger);
                if (anyExplicit)
                {
                    if (!explicitInteraction) continue;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(a.trigger)) continue;   // 其它显式 trigger（含 "none"）排除
                    if (string.Equals(a.clip, defaultIdle, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(a.id, defaultIdle, StringComparison.OrdinalIgnoreCase)) continue;
                }

                string clip = _driver.ResolveClipName(a.clip);
                if (string.IsNullOrEmpty(clip)) continue;

                _entries.Add(new Entry { ActionId = a.id, Clip = clip, Loop = a.loop });
            }
        }

        private static bool IsInteractionTrigger(string trigger)
        {
            return !string.IsNullOrWhiteSpace(trigger) &&
                   string.Equals(trigger.Trim(), InteractionTrigger, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// v22.5 菜单可见性判定（与自动触发解耦）：只有显式 hiddenInMenu:true 才从动作菜单隐藏；
        /// trigger:"none" 不影响菜单可见性，动作仍可在菜单中手动点播。id/clip 为空的动作不可用。
        /// 不得把本判定用于 Build() 的自动触发候选过滤（自动触发仍按 trigger 规则）。
        /// </summary>
        public static bool IsVisibleInMenu(PetManifest.ActionEntry action)
        {
            if (action == null || string.IsNullOrWhiteSpace(action.id) || string.IsNullOrWhiteSpace(action.clip)) return false;
            return !action.hiddenInMenu;
        }

        /// <summary>
        /// 点击入口：按 manifest 顺序轮换下一个互动动作并 one-shot 播放（播完由驱动淡回 Idle）。
        /// 没有候选时返回 false，调用方仍可回退到旧的区域点击逻辑。
        /// </summary>
        public bool TryTriggerFromClick()
        {
            if (_entries.Count == 0 || _driver == null) return false;
            Entry e = _entries[_cursor % _entries.Count];
            _cursor = (_cursor + 1) % _entries.Count;
            _triggerCount++;
            _lastActionId = e.ActionId;
            _lastClip = e.Clip;
            _driver.PlayEx(e.Clip, false, EnterFadeSec, true);
            return true;
        }

        public void Dispose()
        {
            _entries.Clear();
        }
    }
}
