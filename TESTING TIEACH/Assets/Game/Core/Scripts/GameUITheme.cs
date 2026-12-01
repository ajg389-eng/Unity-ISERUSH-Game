using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Applies a cohesive visual language to existing and runtime-created screen UI.
/// World-space labels and gameplay markers are deliberately excluded.
/// </summary>
public class GameUITheme : MonoBehaviour
{
    /// <summary>Keeps a small HUD branch above its menus without reordering their shared canvas.</summary>
    public static void EnsureHudCanvas(Transform root, int sortingOffset)
    {
        if (root == null || root.parent == null) return;
        Canvas parentCanvas = root.parent.GetComponentInParent<Canvas>();
        if (parentCanvas == null || parentCanvas.renderMode == RenderMode.WorldSpace) return;

        Canvas canvas = root.GetComponent<Canvas>();
        if (canvas == null) canvas = root.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingLayerID = parentCanvas.sortingLayerID;
        canvas.sortingOrder = Mathf.Clamp(parentCanvas.sortingOrder + sortingOffset,
            short.MinValue, short.MaxValue);
        canvas.additionalShaderChannels = parentCanvas.additionalShaderChannels;
        if (root.GetComponent<GraphicRaycaster>() == null)
            root.gameObject.AddComponent<GraphicRaycaster>();
    }

    public static void ConfigureScroll(ScrollRect scroll)
    {
        if (scroll == null) return;
        scroll.scrollSensitivity = 15f;
        scroll.inertia = true;
        scroll.decelerationRate = 0.135f;
    }

    // Casual restaurant palette: quiet foundations with restrained warm accents.
    public static readonly Color Charcoal = Hex(0x23, 0x28, 0x30);
    public static readonly Color PanelSlate = Hex(0x2D, 0x34, 0x3E);
    public static readonly Color RaisedSlate = Hex(0x3A, 0x44, 0x50);
    public static readonly Color RaisedSlateHover = Hex(0x4A, 0x56, 0x63);
    public static readonly Color Coral = Hex(0xD9, 0x7A, 0x5F);
    public static readonly Color Peach = Hex(0xE9, 0xA1, 0x7E);
    public static readonly Color Mustard = Hex(0xD8, 0xB3, 0x65);
    public static readonly Color Sage = Hex(0x6F, 0x9D, 0x89);
    public static readonly Color SageHover = Hex(0x86, 0xB3, 0x9F);
    public static readonly Color MutedRed = Hex(0xB8, 0x5C, 0x5C);
    public static readonly Color MutedRedHover = Hex(0xC9, 0x6A, 0x65);
    public static readonly Color Cream = Hex(0xF2, 0xEE, 0xE7);
    public static readonly Color MutedText = Hex(0xB7, 0xBE, 0xC5);

    public static readonly Color Backdrop = WithAlpha(Charcoal, 0.97f);
    public static readonly Color Panel = WithAlpha(PanelSlate, 0.97f);
    public static readonly Color Surface = RaisedSlate;
    public static readonly Color SurfaceHover = RaisedSlateHover;
    public static readonly Color Positive = Sage;
    public static readonly Color PositiveHover = SageHover;
    public static readonly Color Danger = MutedRed;
    public static readonly Color DangerHover = MutedRedHover;
    public static readonly Color Accent = Mustard;
    public static readonly Color PositiveAccent = SageHover;
    public static readonly Color DangerAccent = Peach;
    public static readonly Color TextPrimary = Cream;
    public static readonly Color TextSecondary = MutedText;
    public static readonly Color Edge = new Color(0.08f, 0.095f, 0.115f, 0.82f);

    internal static readonly Color[] StationStatusColors =
    {
        Hex(0x71, 0xD6, 0x82), // Working
        Hex(0xF2, 0x76, 0x76), // Blocked
        Hex(0xFF, 0xA1, 0x5C), // Starved
        Hex(0xF5, 0xD7, 0x63), // Idle
    };

    const int ButtonStyleVersion = 4;
    const float MinimumBodyTextSize = 16f;
    const float MinimumCompactTextSize = 13f;
    static TMP_FontAsset titleScreenFont;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (FindFirstObjectByType<GameUITheme>() != null) return;
        new GameObject("GameUITheme").AddComponent<GameUITheme>();
    }

    void OnEnable() => ApplyToAllCanvases();

    public static void ApplyToAllCanvases()
    {
        var canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var canvas in canvases)
            ApplyToCanvas(canvas);
    }

    /// <summary>Styles a runtime-created Canvas once its UI hierarchy is complete.</summary>
    public static void ApplyToCanvas(Canvas canvas)
    {
        if (canvas == null) return;

        // Font choice is global, including world-space order and worker labels.
        // Only the color and chrome pass is limited to screen-space UI.
        foreach (var text in canvas.GetComponentsInChildren<TextMeshProUGUI>(true))
            ApplyTitleScreenFont(text);

        if (canvas.renderMode == RenderMode.WorldSpace) return;
        ApplyCanvas(canvas);
    }

    /// <summary>Styles a runtime-built UI branch immediately, before its first rendered frame.</summary>
    public static void ApplyTo(Transform root)
    {
        if (root == null) return;
        foreach (var scroll in root.GetComponentsInChildren<ScrollRect>(true)) ConfigureScroll(scroll);
        foreach (var image in root.GetComponentsInChildren<Image>(true)) StyleContainer(image);
        foreach (var button in root.GetComponentsInChildren<Button>(true)) StyleButton(button);
        foreach (var input in root.GetComponentsInChildren<TMP_InputField>(true)) StyleInput(input);
        foreach (var slider in root.GetComponentsInChildren<Slider>(true)) StyleSlider(slider);
        foreach (var toggle in root.GetComponentsInChildren<Toggle>(true)) StyleToggle(toggle);
        foreach (var scrollbar in root.GetComponentsInChildren<Scrollbar>(true)) StyleScrollbar(scrollbar);
        foreach (var text in root.GetComponentsInChildren<TextMeshProUGUI>(true)) StyleText(text);
        DisableDropShadows(root);
    }

    public static void ApplyButton(Button button)
    {
        if (button == null) return;
        GameUIThemeStyled styled = button.GetComponent<GameUIThemeStyled>();
        if (styled != null) styled.styleVersion = 0;
        StyleButton(button);
    }

    static void EnsureHoverFeedback(Button button)
    {
        if (button == null) return;
        if (button.targetGraphic == null)
            button.targetGraphic = button.GetComponent<Graphic>();

        var feedback = button.GetComponent<GameUIThemeHoverFeedback>();
        if (feedback == null)
            feedback = button.gameObject.AddComponent<GameUIThemeHoverFeedback>();
        feedback.Bind(button);
    }

    static void ApplyCanvas(Canvas canvas)
    {
        foreach (var scroll in canvas.GetComponentsInChildren<ScrollRect>(true))
            if (!IsResearchTreeElement(scroll.transform)) ConfigureScroll(scroll);
        foreach (var image in canvas.GetComponentsInChildren<Image>(true))
            if (!IsResearchTreeElement(image.transform)) StyleContainer(image);
        foreach (var button in canvas.GetComponentsInChildren<Button>(true))
            if (!IsResearchTreeElement(button.transform)) StyleButton(button);
        foreach (var input in canvas.GetComponentsInChildren<TMP_InputField>(true))
            if (!IsResearchTreeElement(input.transform)) StyleInput(input);
        foreach (var slider in canvas.GetComponentsInChildren<Slider>(true))
            if (!IsResearchTreeElement(slider.transform)) StyleSlider(slider);
        foreach (var toggle in canvas.GetComponentsInChildren<Toggle>(true))
            if (!IsResearchTreeElement(toggle.transform)) StyleToggle(toggle);
        foreach (var scrollbar in canvas.GetComponentsInChildren<Scrollbar>(true))
            if (!IsResearchTreeElement(scrollbar.transform)) StyleScrollbar(scrollbar);
        foreach (var text in canvas.GetComponentsInChildren<TextMeshProUGUI>(true))
            if (!IsResearchTreeElement(text.transform)) StyleText(text);
        DisableDropShadows(canvas.transform);
    }

    // ResearchTreeUI owns its branch colors and card states. Exclude it from
    // the generic theme pass so those colors stay authoritative.
    static bool IsResearchTreeElement(Transform target)
    {
        return target != null && target.GetComponentInParent<ResearchTreeUI>(true) != null;
    }

    static void DisableDropShadows(Transform root)
    {
        if (root == null) return;
        foreach (var effect in root.GetComponentsInChildren<Shadow>(true))
        {
            if (effect != null && effect.GetType() == typeof(Shadow))
                effect.enabled = false;
        }
    }

    static void StyleContainer(Image image)
    {
        if (image == null || image.GetComponent<GameUIThemeStyled>() != null) return;
        if (image.GetComponent<Button>() != null || image.GetComponent<Toggle>() != null) return;
        if (image.sprite != null || image.color.a < 0.18f) return;

        string name = image.name.ToLowerInvariant();
        if (!ContainsAny(name, "panel", "popup", "window", "dialog", "card", "box", "section",
                "header", "footer", "content", "background", "backdrop", "frame", "bar", "strip")) return;

        Color target = ContainsAny(name, "backdrop", "overlay", "dim") ? Backdrop
            : ContainsAny(name, "header", "section", "footer", "frame") ? Surface : Panel;
        target.a = image.color.a;
        image.color = target;
        image.gameObject.AddComponent<GameUIThemeStyled>();
    }

    static void StyleButton(Button button)
    {
        if (button == null) return;
        EnsureHoverFeedback(button);
        DisableButtonMotion(button);
        var styled = button.GetComponent<GameUIThemeStyled>();
        if (styled != null && styled.styleVersion >= ButtonStyleVersion) return;
        if (button.GetComponentInParent<TitleScreenController>() != null) return;
        var image = button.GetComponent<Image>();
        if (image == null) return;

        var tmp = button.GetComponentInChildren<TextMeshProUGUI>(true);
        var legacy = tmp == null ? button.GetComponentInChildren<Text>(true) : null;
        string label = tmp != null ? tmp.text : legacy != null ? legacy.text : string.Empty;
        // Image-only buttons are often preview click targets, dimmers, swatches,
        // or model thumbnails. Their existing visuals carry functional meaning.
        if (string.IsNullOrWhiteSpace(label))
        {
            if (styled == null) styled = button.gameObject.AddComponent<GameUIThemeStyled>();
            styled.styleVersion = ButtonStyleVersion;
            return;
        }
        string key = (button.name + " " + label).ToLowerInvariant();
        bool tab = key.Contains("tab");
        if (tab)
        {
            ApplyTabChrome(button);
            if (styled == null) styled = button.gameObject.AddComponent<GameUIThemeStyled>();
            styled.styleVersion = ButtonStyleVersion;
            return;
        }

        bool positive = IsPositive(key, image.color);
        bool danger = IsDanger(key, image.color);
        Color normal = danger ? Danger : positive ? Positive : Surface;
        Color hover = danger ? DangerHover : positive ? PositiveHover : SurfaceHover;
        Color accent = danger ? DangerAccent : positive ? PositiveAccent : Accent;

        image.color = normal;
        // The image already contains the final color. ColorTint would multiply it a
        // second time after the pointer state updates, causing the delayed dark flash.
        button.transition = Selectable.Transition.None;
        var colors = button.colors;
        colors.normalColor = normal;
        colors.highlightedColor = hover;
        colors.selectedColor = hover;
        colors.pressedColor = Color.Lerp(hover, Color.black, 0.2f);
        colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.42f);
        colors.colorMultiplier = 1f;
        colors.fadeDuration = 0.08f;
        button.colors = colors;

        var rect = button.transform as RectTransform;
        string trimmedLabel = label.Trim();
        bool compactGlyph = trimmedLabel.Length <= 2
            || ContainsAny(key, "pause", "fastforward", "arrow", "chevron", "info");
        bool substantial = !compactGlyph && rect != null
            && rect.rect.width >= 76f && rect.rect.height >= 30f;
        bool major = substantial && rect.rect.width >= 92f && rect.rect.height >= 34f;

        if (tmp != null)
        {
            ApplyTitleScreenFont(tmp);
            KeepTextReadable(tmp);
            tmp.color = TextPrimary;
            tmp.fontStyle |= FontStyles.Bold;
            if (substantial) tmp.characterSpacing = Mathf.Max(tmp.characterSpacing, 0.8f);
            tmp.raycastTarget = false;
        }
        if (legacy != null)
        {
            legacy.color = TextPrimary;
            legacy.fontSize = Mathf.Max(legacy.fontSize, 14);
            legacy.fontStyle = FontStyle.Bold;
            legacy.raycastTarget = false;
        }

        AddEdge(button.gameObject, substantial ? new Vector2(2f, -2f) : new Vector2(1f, -1f));
        if (major)
        {
            EnsureAccent(button.transform, accent);
        }
        DisableButtonMotion(button);

        if (styled == null) styled = button.gameObject.AddComponent<GameUIThemeStyled>();
        styled.styleVersion = ButtonStyleVersion;
    }

    /// <summary>
    /// Applies the one authoritative tab appearance and selected state immediately.
    /// Tab controllers call this directly so the periodic global theme cannot cause a flash.
    /// </summary>
    public static void ApplyTabButton(Button button, bool active)
    {
        if (button == null) return;
        // Scene-authored tabs may already have a styled marker, but they can
        // still retain Unity's default hover transition. Always normalize the
        // selectable and border state so hovering cannot change the outline
        // thickness or add a second border.
        EnsureHoverFeedback(button);
        button.transition = Selectable.Transition.None;
        NormalizeTabOutline(button);
        DisableButtonMotion(button);
        var styled = button.GetComponent<GameUIThemeStyled>();
        if (styled == null || styled.styleVersion < ButtonStyleVersion)
            ApplyTabChrome(button);

        var image = button.targetGraphic as Image ?? button.GetComponent<Image>();
        if (image != null)
        {
            image.color = active ? HudTabColors.Active : HudTabColors.Idle;
            button.GetComponent<GameUIThemeHoverFeedback>()?.SetBaseColor(image.color);
        }

        if (styled == null) styled = button.gameObject.AddComponent<GameUIThemeStyled>();
        styled.styleVersion = ButtonStyleVersion;
    }

    static void NormalizeTabOutline(Button button)
    {
        if (button == null) return;

        var outlines = button.GetComponents<Outline>();
        Outline outline = outlines.Length > 0 ? outlines[0] : button.gameObject.AddComponent<Outline>();
        for (int i = 1; i < outlines.Length; i++)
        {
            if (outlines[i] != null)
                UnityEngine.Object.Destroy(outlines[i]);
        }

        outline.effectColor = Edge;
        outline.effectDistance = new Vector2(2f, -2f);
        outline.useGraphicAlpha = true;
        outline.enabled = true;
    }

    /// <summary>Selected-state styling for short flow chips that behave like compact tabs.</summary>
    public static void ApplyCompactTabButton(Button button, bool active)
    {
        if (button == null) return;
        EnsureHoverFeedback(button);
        button.transition = Selectable.Transition.None;

        var image = button.targetGraphic as Image ?? button.GetComponent<Image>();
        if (image != null)
            image.color = active ? HudTabColors.Active : HudTabColors.Idle;

        var tmp = button.GetComponentInChildren<TextMeshProUGUI>(true);
        if (tmp != null)
        {
            ApplyTitleScreenFont(tmp);
            KeepTextReadable(tmp);
            tmp.color = TextPrimary;
            tmp.fontStyle = FontStyles.Bold;
            tmp.raycastTarget = false;
        }

        AddEdge(button.gameObject, new Vector2(1f, -1f));

        DisableButtonMotion(button);

        var styled = button.GetComponent<GameUIThemeStyled>();
        if (styled == null) styled = button.gameObject.AddComponent<GameUIThemeStyled>();
        styled.styleVersion = ButtonStyleVersion;
    }

    /// <summary>
    /// Adds the shared font, edge, and shadow to a compact control without
    /// replacing colors managed by its gameplay state or scaling its text.
    /// An optional accent colors the label and its corresponding side marker.
    /// </summary>
    public static void ApplyCompactControlEffects(Button button, Color? accent = null)
    {
        if (button == null) return;
        EnsureHoverFeedback(button);
        button.transition = Selectable.Transition.None;

        var tmp = button.GetComponentInChildren<TextMeshProUGUI>(true);
        if (tmp != null)
        {
            ApplyTitleScreenFont(tmp);
            KeepTextReadable(tmp);
            tmp.color = accent ?? TextPrimary;
            tmp.fontStyle |= FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.raycastTarget = false;
            if (accent.HasValue && tmp.GetComponent<GameUIThemeStyled>() == null)
                tmp.gameObject.AddComponent<GameUIThemeStyled>();
        }

        AddEdge(button.gameObject, new Vector2(1f, -1f));
        if (accent.HasValue) EnsureAccent(button.transform, accent.Value);

        DisableButtonMotion(button);

        var styled = button.GetComponent<GameUIThemeStyled>();
        if (styled == null) styled = button.gameObject.AddComponent<GameUIThemeStyled>();
        styled.styleVersion = ButtonStyleVersion;
    }

    static void ApplyTabChrome(Button button)
    {
        if (button == null) return;
        EnsureHoverFeedback(button);
        button.transition = Selectable.Transition.None;

        var tmp = button.GetComponentInChildren<TextMeshProUGUI>(true);
        if (tmp != null)
        {
            ApplyTitleScreenFont(tmp);
            tmp.color = TextPrimary;
            tmp.fontSize = 20f;
            tmp.enableAutoSizing = false;
            tmp.fontStyle = FontStyles.Bold;
            tmp.characterSpacing = 0.8f;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Truncate;
            tmp.raycastTarget = false;
        }

        var legacy = tmp == null ? button.GetComponentInChildren<Text>(true) : null;
        if (legacy != null)
        {
            legacy.color = TextPrimary;
            legacy.fontSize = 20;
            legacy.fontStyle = FontStyle.Bold;
            legacy.alignment = TextAnchor.MiddleCenter;
            legacy.raycastTarget = false;
        }

        AddEdge(button.gameObject, new Vector2(2f, -2f));

        var accent = button.transform.Find("ThemeAccent");
        if (accent != null) accent.gameObject.SetActive(false);

        DisableButtonMotion(button);
    }

    static void DisableButtonMotion(Button button)
    {
        var motion = button != null ? button.GetComponent<GameUIThemeButtonMotion>() : null;
        if (motion != null) motion.DisableMotion();
    }

    static void StyleInput(TMP_InputField input)
    {
        if (input == null || input.GetComponent<GameUIThemeStyled>() != null) return;
        var image = input.GetComponent<Image>();
        if (image != null) image.color = Surface;
        if (input.textComponent != null)
        {
            if (input.textComponent is TextMeshProUGUI inputTextUi)
            {
                ApplyTitleScreenFont(inputTextUi);
                KeepTextReadable(inputTextUi);
            }
            input.textComponent.color = TextPrimary;
        }
        if (input.placeholder is TMP_Text placeholder)
        {
            if (placeholder is TextMeshProUGUI placeholderUi)
            {
                ApplyTitleScreenFont(placeholderUi);
                KeepTextReadable(placeholderUi);
            }
            placeholder.color = TextSecondary;
        }
        AddEdge(input.gameObject, new Vector2(1f, -1f));
        input.gameObject.AddComponent<GameUIThemeStyled>();
    }

    static void StyleSlider(Slider slider)
    {
        if (slider == null || slider.GetComponent<GameUIThemeStyled>() != null) return;
        foreach (var image in slider.GetComponentsInChildren<Image>(true))
        {
            string name = image.name.ToLowerInvariant();
            if (name.Contains("fill")) image.color = Accent;
            else if (name.Contains("handle")) image.color = TextPrimary;
            else if (name.Contains("background")) image.color = Backdrop;
        }
        slider.gameObject.AddComponent<GameUIThemeStyled>();
    }

    static void StyleToggle(Toggle toggle)
    {
        if (toggle == null || toggle.GetComponent<GameUIThemeStyled>() != null) return;
        if (toggle.targetGraphic is Image background) background.color = Surface;
        if (toggle.graphic is Image check) check.color = PositiveAccent;
        AddEdge(toggle.gameObject, new Vector2(1f, -1f));
        toggle.gameObject.AddComponent<GameUIThemeStyled>();
    }

    static void StyleScrollbar(Scrollbar scrollbar)
    {
        if (scrollbar == null || scrollbar.GetComponent<GameUIThemeStyled>() != null) return;
        var background = scrollbar.GetComponent<Image>();
        if (background != null) background.color = new Color(Backdrop.r, Backdrop.g, Backdrop.b, 0.9f);
        if (scrollbar.targetGraphic is Image handle) handle.color = SurfaceHover;
        scrollbar.gameObject.AddComponent<GameUIThemeStyled>();
    }

    static void StyleText(TextMeshProUGUI text)
    {
        if (text == null || text.GetComponent<GameUIThemeStyled>() != null) return;
        ApplyTitleScreenFont(text);
        KeepTextReadable(text);
        if (IsNeutral(text.color))
            text.color = text.color.a < 0.8f ? TextSecondary : TextPrimary;
        else if (text.color.r > text.color.g * 1.25f)
            text.color = Danger;
        else if (text.color.g > text.color.r * 1.15f)
            text.color = SageHover;
        else
            text.color = Accent;
        text.gameObject.AddComponent<GameUIThemeStyled>();
    }

    static void KeepTextReadable(TMP_Text text)
    {
        if (text == null || text.GetComponent<GameUIThemeStyled>() != null) return;
        string controlName = text.name.ToLowerInvariant();
        Transform parent = text.transform.parent;
        if (parent != null) controlName += " " + parent.name.ToLowerInvariant();
        bool compact = ContainsAny(controlName, "badge", "count", "quantity", "hotkey",
            "shortcut", "targetminus", "targetplus", "cartcount", "iconlabel")
            || (text.text != null && text.text.Trim().Length <= 2
                && text.GetComponentInParent<Button>() != null);
        float minimum = compact ? MinimumCompactTextSize : MinimumBodyTextSize;

        // Preserve authored auto-size ranges. Raising both bounds here made compact
        // labels overflow and changed their size after a refresh.
        if (!text.enableAutoSizing)
            text.fontSize = Mathf.Max(text.fontSize, minimum);
    }

    /// <summary>
    /// Uses the actual title-screen button font as the single source for game UI.
    /// This avoids a second font setting drifting away from the title screen later.
    /// </summary>
    public static void ApplyTitleScreenFont(TextMeshProUGUI text)
    {
        if (text == null) return;
        var font = ResolveTitleScreenFont();
        if (font != null && text.font != font)
            text.font = font;
    }

    static TMP_FontAsset ResolveTitleScreenFont()
    {
        if (titleScreenFont != null) return titleScreenFont;

        var titleScreens = FindObjectsByType<TitleScreenController>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var titleScreen in titleScreens)
        {
            if (titleScreen == null) continue;
            Button[] sources =
            {
                titleScreen.playButton,
                titleScreen.settingsButton,
                titleScreen.exitButton
            };
            foreach (var source in sources)
            {
                if (source == null) continue;
                var label = source.GetComponentInChildren<TextMeshProUGUI>(true);
                if (label != null && label.font != null)
                {
                    titleScreenFont = label.font;
                    return titleScreenFont;
                }
            }
        }

        titleScreenFont = TMP_Settings.defaultFontAsset;
        return titleScreenFont;
    }

    static void AddEdge(GameObject target, Vector2 distance)
    {
        if (target == null || target.GetComponent<Graphic>() == null) return;
        var outline = target.GetComponent<Outline>();
        if (outline == null) outline = target.AddComponent<Outline>();
        outline.effectColor = Edge;
        outline.effectDistance = distance;
        outline.useGraphicAlpha = true;
    }

    static void EnsureAccent(Transform button, Color color)
    {
        Transform existing = button.Find("ThemeAccent");
        GameObject go = existing != null ? existing.gameObject : null;
        if (go == null)
        {
            go = new GameObject("ThemeAccent", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(button, false);
        }
        var rect = (RectTransform)go.transform;
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(7f, -6f);
        var image = go.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        go.transform.SetAsFirstSibling();
    }

    static bool IsPositive(string key, Color current)
    {
        if (key.Contains("expandflow")) return false;
        return ContainsAny(key, "play", "resume", "continue", "apply", "confirm", "finish", "enable",
            "hire", "buy", "purchase", "order", "add", "create", "assign", "upgrade", "expand")
            || (current.g > current.r * 1.2f && current.g > current.b * 1.08f);
    }

    static bool IsDanger(string key, Color current)
    {
        return ContainsAny(key, "exit", "quit", "fire", "delete", "remove", "clear", "cancel", "disable", "targetminus");
    }

    static bool ContainsAny(string value, params string[] terms)
    {
        foreach (string term in terms)
            if (value.Contains(term)) return true;
        return false;
    }

    static Color Hex(byte r, byte g, byte b)
    {
        return new Color(r / 255f, g / 255f, b / 255f, 1f);
    }

    static Color WithAlpha(Color color, float alpha)
    {
        return new Color(color.r, color.g, color.b, alpha);
    }

    static bool IsNeutral(Color color)
    {
        float min = Mathf.Min(color.r, Mathf.Min(color.g, color.b));
        float max = Mathf.Max(color.r, Mathf.Max(color.g, color.b));
        return max - min < 0.16f;
    }
}

public sealed class GameUIThemeStyled : MonoBehaviour
{
    public int styleVersion;
}

/// <summary>
/// Adds an immediate hover state even when a button intentionally uses
/// Selectable.Transition.None to avoid the delayed tint flash in this UI.
/// </summary>
public sealed class GameUIThemeHoverFeedback : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    Graphic targetGraphic;
    Color baseColor;
    Color displayedHoverColor;
    bool pointerInside;

    void Awake()
    {
        Bind(GetComponent<Button>());
    }

    public void Bind(Button button)
    {
        targetGraphic = button != null && button.targetGraphic != null
            ? button.targetGraphic
            : GetComponent<Graphic>();
    }

    /// <summary>
    /// Lets gameplay state changes update the non-hover color without removing
    /// the hover tint when the pointer is still over the button.
    /// </summary>
    public void SetBaseColor(Color color)
    {
        baseColor = color;
        if (pointerInside)
            ApplyHoverColor();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (targetGraphic == null || pointerInside) return;
        pointerInside = true;
        baseColor = targetGraphic.color;
        ApplyHoverColor();
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (!pointerInside) return;
        pointerInside = false;
        if (targetGraphic != null)
            targetGraphic.color = baseColor;
        displayedHoverColor = Color.clear;
    }

    void LateUpdate()
    {
        if (!pointerInside || targetGraphic == null) return;

        // Some controls pulse or change selected state every frame. Rebase the
        // hover tint around that new color rather than allowing it to cancel
        // the hover state.
        if (!Approximately(targetGraphic.color, displayedHoverColor))
        {
            baseColor = targetGraphic.color;
            ApplyHoverColor();
        }
    }

    void ApplyHoverColor()
    {
        if (targetGraphic == null) return;
        displayedHoverColor = Color.Lerp(baseColor, Color.white, 0.16f);
        targetGraphic.color = displayedHoverColor;
    }

    static bool Approximately(Color a, Color b)
    {
        return Mathf.Abs(a.r - b.r) < 0.002f
            && Mathf.Abs(a.g - b.g) < 0.002f
            && Mathf.Abs(a.b - b.b) < 0.002f
            && Mathf.Abs(a.a - b.a) < 0.002f;
    }
}

public sealed class GameUIThemeButtonMotion : MonoBehaviour,
    IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
{
    Vector3 restScale;
    float targetScale = 1f;
    float hoverScale = 1.025f;
    float pressedScale = 0.98f;

    void Awake() => restScale = transform.localScale;

    public void EnableMotion(float hover, float pressed)
    {
        if (restScale == Vector3.zero) restScale = transform.localScale;
        hoverScale = hover;
        pressedScale = pressed;
        targetScale = 1f;
        enabled = true;
    }

    public void DisableMotion()
    {
        targetScale = 1f;
        transform.localScale = restScale == Vector3.zero ? Vector3.one : restScale;
        enabled = false;
    }

    void Update()
    {
        transform.localScale = Vector3.Lerp(
            transform.localScale,
            restScale * targetScale,
            14f * Time.unscaledDeltaTime);
    }

    public void OnPointerEnter(PointerEventData eventData) => targetScale = hoverScale;
    public void OnPointerExit(PointerEventData eventData) => targetScale = 1f;
    public void OnPointerDown(PointerEventData eventData) => targetScale = pressedScale;
    public void OnPointerUp(PointerEventData eventData) => targetScale = hoverScale;
}
