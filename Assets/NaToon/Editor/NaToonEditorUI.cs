#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace lilToon
{
    public enum NaCalloutKind
    {
        Info,
        Success,
        Warning
    }

    /// <summary>
    /// Minimal native-Unity / lilToon-style IMGUI helper shared by NaToon panels.
    /// Uses native ShurikenModuleTitle foldout bars, neutral helpBox containers, and standard Unity controls
    /// (zero Texture2D leaks, zero off-OnGUI EditorStyles access, adaptive Pro/Personal skins).
    /// </summary>
    public static class NaToonEditorUI
    {
        // Semantic color tokens retained for caller compatibility; rendered neutrally to match lilToon restraint.
        public static readonly Color AccentBrand  = new Color(0.55f, 0.58f, 0.64f, 1f);
        public static readonly Color AccentRamp   = new Color(0.55f, 0.58f, 0.64f, 1f);
        public static readonly Color AccentLight  = new Color(0.55f, 0.58f, 0.64f, 1f);
        public static readonly Color AccentShadow = new Color(0.55f, 0.58f, 0.64f, 1f);
        public static readonly Color AccentHair   = new Color(0.55f, 0.58f, 0.64f, 1f);
        public static readonly Color AccentSpec   = new Color(0.55f, 0.58f, 0.64f, 1f);
        public static readonly Color AccentOk     = new Color(0.55f, 0.58f, 0.64f, 1f);
        public static readonly Color AccentWarn   = new Color(0.75f, 0.62f, 0.35f, 1f);
        public static readonly Color AccentMuted  = new Color(0.48f, 0.50f, 0.54f, 1f);

        private static bool s_StylesReady;
        private static bool s_LastProSkin;

        private static GUIStyle s_FoldoutBar;
        private static GUIStyle s_SectionTitle;
        private static GUIStyle s_StatusOn;
        private static GUIStyle s_StatusOff;
        private static GUIStyle s_BoxStyle;
        private static GUIStyle s_SubHeader;
        private static GUIStyle s_LinkLabel;
        private static GUIStyle s_MiniMuted;
        private static GUIStyle s_RightMuted;

        private static bool IsDark => EditorGUIUtility.isProSkin;
        private static Color MainText    => IsDark ? new Color(0.86f, 0.87f, 0.89f, 1f) : new Color(0.12f, 0.13f, 0.15f, 1f);
        private static Color MutedText   => IsDark ? new Color(0.58f, 0.60f, 0.64f, 1f) : new Color(0.38f, 0.40f, 0.44f, 1f);
        private static Color LineColor   => IsDark ? new Color(1f, 1f, 1f, 0.12f)       : new Color(0f, 0f, 0f, 0.16f);
        public  static Color ZebraAltBg  => IsDark ? new Color(1f, 1f, 1f, 0.03f)       : new Color(0f, 0f, 0f, 0.03f);

        private static void EnsureStyles()
        {
            if (s_StylesReady && s_LastProSkin == IsDark && s_FoldoutBar != null) return;
            s_LastProSkin = IsDark;

            s_FoldoutBar = new GUIStyle("ShurikenModuleTitle")
            {
                font = EditorStyles.label.font,
                fontSize = EditorStyles.label.fontSize,
                fontStyle = FontStyle.Bold,
                border = new RectOffset(15, 7, 4, 4),
                fixedHeight = 22f,
                contentOffset = new Vector2(20f, -2f),
                margin = new RectOffset(0, 0, 2, 0)
            };

            s_SectionTitle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            s_SectionTitle.normal.textColor = MainText;

            s_StatusOn = new GUIStyle(EditorStyles.miniLabel)
            {
                fontSize = 10,
                alignment = TextAnchor.MiddleRight,
                padding = new RectOffset(0, 0, 0, 0)
            };
            s_StatusOn.normal.textColor = IsDark ? new Color(0.76f, 0.80f, 0.86f, 1f) : new Color(0.20f, 0.25f, 0.34f, 1f);

            s_StatusOff = new GUIStyle(EditorStyles.miniLabel)
            {
                fontSize = 10,
                alignment = TextAnchor.MiddleRight,
                padding = new RectOffset(0, 0, 0, 0)
            };
            s_StatusOff.normal.textColor = IsDark ? new Color(0.46f, 0.48f, 0.52f, 1f) : new Color(0.50f, 0.52f, 0.56f, 1f);

            s_BoxStyle = new GUIStyle(EditorStyles.helpBox)
            {
                padding = new RectOffset(8, 8, 6, 6),
                margin = new RectOffset(0, 0, 0, 3)
            };

            s_SubHeader = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(0, 0, 2, 1)
            };
            s_SubHeader.normal.textColor = MainText;

            s_LinkLabel = new GUIStyle(EditorStyles.linkLabel)
            {
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
            };

            s_MiniMuted = new GUIStyle(EditorStyles.wordWrappedMiniLabel)
            {
                fontSize = 10
            };
            s_MiniMuted.normal.textColor = MutedText;

            s_RightMuted = new GUIStyle(EditorStyles.miniLabel)
            {
                fontSize = 10,
                alignment = TextAnchor.MiddleRight
            };
            s_RightMuted.normal.textColor = MutedText;

            s_StylesReady = true;
        }

        public static GUIStyle LinkStyle
        {
            get { EnsureStyles(); return s_LinkLabel; }
        }

        public static GUIStyle MiniMutedStyle
        {
            get { EnsureStyles(); return s_MiniMuted; }
        }

        /// <summary>
        /// Minimal 1-line Unity header (title + muted right tag + thin separator).
        /// </summary>
        public static void DrawBrandBanner(string title, string subtitle, string badgeText, Color? accentOpt = null)
        {
            EnsureStyles();
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            if (!string.IsNullOrEmpty(badgeText))
            {
                EditorGUILayout.LabelField(badgeText, s_RightMuted, GUILayout.Width(Mathf.Clamp(badgeText.Length * 9f + 8f, 44f, 120f)));
            }
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(subtitle))
            {
                EditorGUILayout.LabelField(subtitle, s_MiniMuted);
            }
            DrawLine();
        }

        /// <summary>
        /// Native Unity segmented toolbar.
        /// </summary>
        public static int DrawSegmentedTabs(int selected, string[] labels, Color accent, float height = 22f)
        {
            if (labels == null || labels.Length == 0) return selected;
            return GUILayout.Toolbar(selected, labels, GUILayout.Height(Mathf.Clamp(height, 19f, 22f)));
        }

        /// <summary>
        /// Native lilToon-style ShurikenModuleTitle foldout bar with disclosure triangle and quiet right status text.
        /// </summary>
        public static bool DrawSectionHeader(
            ref bool foldout,
            string title,
            Color accent,
            bool? statusOn = null,
            string statusText = null)
        {
            EnsureStyles();
            EditorGUILayout.Space(2);
            Rect r = GUILayoutUtility.GetRect(16f, 22f, s_FoldoutBar);

            if (Event.current.type == EventType.Repaint)
            {
                GUI.Box(r, GUIContent.none, s_FoldoutBar);
                Rect toggleRect = new Rect(r.x + 4f, r.y + 4f, 13f, 13f);
                EditorStyles.foldout.Draw(toggleRect, false, false, foldout, false);
            }

            bool drawBody = foldout;
            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && r.Contains(Event.current.mousePosition))
            {
                foldout = !foldout;
                Event.current.Use();
            }

            bool hasStatus = statusOn.HasValue || !string.IsNullOrEmpty(statusText);
            float statusW = hasStatus ? 64f : 4f;
            GUI.Label(new Rect(r.x + 20f, r.y, r.width - statusW - 22f, r.height), title, s_SectionTitle);

            if (hasStatus)
            {
                bool on = statusOn ?? true;
                string txt = !string.IsNullOrEmpty(statusText) ? statusText : (on ? "开启" : "关闭");
                GUI.Label(new Rect(r.xMax - statusW - 6f, r.y, statusW, r.height), txt, on ? s_StatusOn : s_StatusOff);
            }

            return drawBody;
        }

        /// <summary>
        /// Neutral native Unity helpBox container matching lilToon's clean boxOuter feel.
        /// </summary>
        public static void BeginCard(Color? leftAccent = null)
        {
            EnsureStyles();
            EditorGUILayout.BeginVertical(s_BoxStyle);
        }

        public static void EndCard()
        {
            EditorGUILayout.EndVertical();
        }

        /// <summary>
        /// Quiet bold sub-header with 1px hairline separator.
        /// </summary>
        public static void DrawSubHeader(string text, Color? accent = null)
        {
            EnsureStyles();
            EditorGUILayout.Space(3);
            EditorGUILayout.LabelField(text, s_SubHeader);
            DrawLine();
        }

        /// <summary>
        /// Native Unity HelpBox callout.
        /// </summary>
        public static void DrawCallout(string message, NaCalloutKind kind)
        {
            MessageType mt = kind == NaCalloutKind.Warning ? MessageType.Warning : MessageType.None;
            EditorGUILayout.HelpBox(message, mt);
        }

        /// <summary>
        /// Native Unity button (restrained height, no neon background fills).
        /// </summary>
        public static bool DrawAccentButton(string label, Color accent, float height = 22f)
        {
            return GUILayout.Button(label, GUILayout.Height(Mathf.Clamp(height, 19f, 24f)));
        }

        private static void DrawLine()
        {
            Rect r = EditorGUILayout.GetControlRect(false, 1f);
            EditorGUI.DrawRect(r, LineColor);
        }
    }
}
#endif
