using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace ADOFAIEditorStudio.Ui
{
    /// <summary>
    /// 按钮的四种变体。颜色全部从 <see cref="UiTheme.Current"/> 取，
    /// 换主题时不改这里一行。
    /// </summary>
    internal enum UiButtonVariant
    {
        /// <summary>主操作：确认 / 创建 / 保存。实色强调底。</summary>
        Primary,
        /// <summary>次要操作：取消 / 不保存。凸起面底。</summary>
        Secondary,
        /// <summary>危险操作：删除 / 断开 / 清空。实色危险底。</summary>
        Danger,
        /// <summary>最低干扰：图标钮、行内小按钮。无底，只有悬停时浮起。</summary>
        Ghost,
    }

    /// <summary>
    /// 给一颗按钮挂上「常态 → 悬停 → 按下 → 抬起」这套状态矩阵。
    ///
    /// **为什么手写而不是用 UITK 的 `Button`。**
    /// 游戏没打包 `ThemeStyleSheet`（`UiToolkitHost` 里有记录），UITK 自带控件
    /// 的默认样式全是空的 —— `Button` 建出来就是一坨无底色无边框的文字，
    /// 还得用 `:hover` / `:active` 伪类才好看，而伪类只能靠 .uss 写，
    /// 玩家包里又编译不了 .uss。所以内联 `style.*` + 事件分支是唯一可行的路。
    ///
    /// **过渡只挂四个属性**（`background-color` / `scale` / 两条边框色）。
    /// 别挂 `width` / `height`：那会让布局每帧重排，一处误用就是整屏卡顿。
    /// 数值取 <see cref="UiMotion.Fast"/>（0.12s），和项目里其它过渡同一档。
    ///
    /// **按下回调走 `PointerUpEvent`，并在抬起时自己判断指针还在不在钮上。**
    /// UITK 在 `PointerDownEvent` 时会把指针捕获给目标元素，所以哪怕手指已经
    /// 滑出按钮，抬起事件还是会回到这颗按钮 —— 不自己判断的话，
    /// 「按下、滑出去、松手」会误触发（`Clickable.ProcessUpEvent` 里
    /// 也是这么判的）。这一条同时修掉了原来「按下即执行」的手感问题。
    /// </summary>
    internal static class UiButtonSkin
    {
        /// <summary>
        /// 挂状态矩阵。
        /// </summary>
        /// <param name="box">按钮本体。它的直接子节点是文字。</param>
        /// <param name="variant">配色变体。</param>
        /// <param name="onClick">抬起且指针仍在钮上时调用。null 表示只做视觉。</param>
        internal static void Attach(VisualElement box, UiButtonVariant variant, Action onClick)
        {
            if (box == null)
            {
                return;
            }

            Color normal, hover, press, textColor, borderNormal, borderHover;
            ResolveColors(variant, out normal, out hover, out press,
                out textColor, out borderNormal, out borderHover);

            box.style.backgroundColor = normal;
            box.style.borderTopColor = borderNormal;
            box.style.borderBottomColor = borderNormal;
            box.style.borderLeftColor = borderNormal;
            box.style.borderRightColor = borderNormal;

            ApplyTextColor(box, textColor);

            // 四个属性各配一条 120ms 过渡。属性名必须写全称 ——
            // 简写（border-color）在 transitionProperty 里虽然能匹配
            // （`StylePropertyUtil.IsMatchingShorthand` 支持），但这里
            // 写全称更直白，也不依赖那条分支。
            box.style.transitionDuration = new List<TimeValue> { UiMotion.Fast };
            box.style.transitionTimingFunction =
                new List<EasingFunction> { EasingMode.EaseOutCubic };
            box.style.transitionProperty = new List<StylePropertyName>
            {
                "background-color", "scale",
                "border-top-color", "border-bottom-color",
                "border-left-color", "border-right-color",
            };

            // 缩放绕中心。UITK 的默认 transformOrigin 本来就是 50% 50%，
            // 但显式写一次，免得将来谁改成别的值把这颗按钮带歪。
            box.style.transformOrigin = TransformOrigin.Initial();
            box.style.scale = new Scale(Vector2.one);

            bool hovering = false;
            bool pressing = false;

            box.RegisterCallback<PointerEnterEvent>(delegate
            {
                hovering = true;
                if (!pressing)
                {
                    box.style.backgroundColor = hover;
                    SetBorder(box, borderHover);
                }
            });

            box.RegisterCallback<PointerLeaveEvent>(delegate
            {
                hovering = false;
                // **按着出去也要松回来。** 指针捕获让抬起事件仍回到这里，
                // 但视觉上离开就该回到常态，否则松松手才发现还是按下色。
                pressing = false;
                box.style.backgroundColor = normal;
                box.style.scale = new Scale(Vector2.one);
                SetBorder(box, borderNormal);
            });

            box.RegisterCallback<PointerDownEvent>(delegate (PointerDownEvent evt)
            {
                if (evt.button != 0)
                {
                    return;
                }
                pressing = true;
                box.style.backgroundColor = press;
                box.style.scale = new Scale(new Vector2(UiMotion.PressScale, UiMotion.PressScale));
                SetBorder(box, borderHover);
            });

            box.RegisterCallback<PointerUpEvent>(delegate (PointerUpEvent evt)
            {
                if (evt.button != 0 || !pressing)
                {
                    return;
                }
                pressing = false;
                box.style.scale = new Scale(Vector2.one);
                box.style.backgroundColor = hovering ? hover : normal;
                SetBorder(box, hovering ? borderHover : borderNormal);

                // 指针已滑出按钮就不算点击 —— 指针捕获会把抬起事件送回来，
                // 这里必须自己判一次（和 Clickable.ProcessUpEvent 同一条规矩）。
                if (onClick != null && box.worldBound.Contains(evt.position))
                {
                    onClick();
                }
            });
        }

        /// <summary>
        /// 按变体取六个颜色：底色的常态 / 悬停 / 按下，文字色，边框的常态 / 悬停。
        ///
        /// **危险色的文字和边框是白色的**，主色的文字压在橙底上要用深色 ——
        /// 这两个的对比方向相反，不能共用一套。
        /// </summary>
        private static void ResolveColors(UiButtonVariant variant,
            out Color normal, out Color hover, out Color press,
            out Color textColor, out Color borderNormal, out Color borderHover)
        {
            UiTheme theme = UiTheme.Current;
            switch (variant)
            {
                case UiButtonVariant.Primary:
                    normal = theme.ActionPrimary;
                    hover = theme.ActionPrimaryHover;
                    press = theme.ActionPrimaryPressed;
                    textColor = theme.TextOnAccent;
                    borderNormal = theme.ActionPrimary;
                    borderHover = theme.ActionPrimaryHover;
                    break;

                case UiButtonVariant.Danger:
                    normal = theme.FeedbackDanger;
                    hover = theme.FeedbackDangerHover;
                    press = theme.FeedbackDangerPressed;
                    textColor = theme.TextOnDanger;
                    borderNormal = theme.FeedbackDanger;
                    borderHover = theme.FeedbackDangerHover;
                    break;

                case UiButtonVariant.Ghost:
                    // 常态完全透明，悬停才浮起来一档。给图标钮、行内小按钮用。
                    normal = Color.clear;
                    hover = theme.SurfaceRaisedHover;
                    press = theme.SurfaceRaisedPressed;
                    textColor = theme.TextSecondary;
                    borderNormal = Color.clear;
                    borderHover = Color.clear;
                    break;

                default:
                    normal = theme.SurfaceRaised;
                    hover = theme.SurfaceRaisedHover;
                    press = theme.SurfaceRaisedPressed;
                    textColor = theme.TextPrimary;
                    borderNormal = theme.BorderHairline;
                    borderHover = theme.BorderStrong;
                    break;
            }
        }

        private static void SetBorder(VisualElement box, Color color)
        {
            box.style.borderTopColor = color;
            box.style.borderBottomColor = color;
            box.style.borderLeftColor = color;
            box.style.borderRightColor = color;
        }

        /// <summary>
        /// 把按钮里所有文字节点的颜色改掉。
        ///
        /// 只认 `TextElement`（Label / Button / TextElement 都是它），
        /// 别的子节点跳过 —— 图标钮里可能挂的是 `VisualElement`。
        /// </summary>
        private static void ApplyTextColor(VisualElement box, Color color)
        {
            for (int i = 0; i < box.childCount; i++)
            {
                TextElement text = box[i] as TextElement;
                if (text != null)
                {
                    text.style.color = color;
                }
            }
        }
    }
}
