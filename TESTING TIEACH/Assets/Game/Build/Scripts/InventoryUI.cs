using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class InventoryUI : MonoBehaviour
{
    static readonly KeyCode[] NumberRowTabKeys =
    {
        KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3,
        KeyCode.Alpha4, KeyCode.Alpha5, KeyCode.Alpha6,
        KeyCode.Alpha7, KeyCode.Alpha8, KeyCode.Alpha9
    };

    public const string ContentBoxName = "ContentBox";
    public const string TabBarName = "TabBar";
    public const string StationsPanelName = "StationsPanel";
    const float StationsActionFooterHeight = 120f;
    const float StationsActionBarLift = 24f;
    public const string FloorPanelName = "FloorPanel";
    public const string CustomizePanelName = "CustomizePanel";

    public GameModeManager modeManager;
    public InventoryManager inventory;
    public GridManager grid;
    public MoneyManager money;

    [Header("Build Mode Button")]
    public Button inventoryButton;
    public GameObject panel;

    [Header("List")]
    public Transform contentParent;
    [Tooltip("Square card prefab (InventoryItemCard). Create via Game → Setup Inventory Item Cards.")]
    public GameObject rowPrefab;
    public bool useSquareCards = true;
    [Tooltip("When true, GridLayoutGroup cell size/spacing on Content are left alone for scene editing.")]
    public bool useSceneGridLayout = true;
    public Vector2 cardCellSize = new Vector2(170f, 250f);
    public Vector2 cardSpacing = new Vector2(12f, 12f);

    [Header("Tabs (scene)")]
    [Tooltip("When true, ContentBox / TabBar layout is left alone so you can edit it in the scene.")]
    public bool useSceneLayout = true;
    public Button[] tabButtons;
    public GameObject[] tabPanels;

    [Header("Grid Expansion")]
    [Tooltip("Cells added along width (+X) per purchase.")]
    public int expandWidth = 1;
    [Tooltip("Cells added along depth (+Z) per purchase.")]
    public int expandHeight = 1;

    const int InitialFloorExpansionCost = 500;
    const int FloorExpansionCostIncrease = 100;

    GameObject expansionPreviewObject;
    Mesh expansionPreviewMesh;
    MeshCollider expansionPreviewCollider;
    MeshRenderer expansionPreviewRenderer;
    Material expansionPreviewMaterial;
    Canvas expansionPreviewCanvas;
    Canvas expansionPreviewWestCanvas;
    Canvas expansionPreviewSouthCanvas;
    TextMeshProUGUI expansionPreviewWestLabel;
    TextMeshProUGUI expansionPreviewSouthLabel;
    GameObject expansionConfirmRoot;
    TextMeshProUGUI expansionConfirmDetails;
    Button expansionConfirmButton;
    float previewCellSize = -1f;
    Vector3 previewOrigin;
    int displayedStationUnlockProgress = int.MinValue;
    bool expandUiBuilt;
    Transform floorContentParent;
    int activeTab;
    int displayedMilestoneStage = -1;
    ManagementTabInfoUI tabInfoUI;
    MainHudTabs cachedHudTabs;
    ManagementScreenController cachedManagementScreen;
    float nextReferenceRefresh;
    bool expansionStateKnown;
    int displayedFloorWidth, displayedFloorHeight, displayedExpandWidth, displayedExpandHeight;
    bool displayedGridAvailable, displayedCanExpand;
    bool displayedShiftInProgress;
    bool cardsSnapshotValid;
    int displayedCardsSignature;
    Transform displayedCardsParent;
    readonly List<GameObject> displayedCardRows = new List<GameObject>();
    GameObject boundTabsPanel;

    void Start()
    {
        RefreshNavigationReferences();
        TopHudBar.ApplyHudPanelScale(panel != null ? panel.transform as RectTransform : null);
        if (grid == null) grid = GridManager.Instance != null ? GridManager.Instance : FindObjectOfType<GridManager>();
        if (money == null) money = FindObjectOfType<MoneyManager>();

        if (inventoryButton)
            inventoryButton.onClick.AddListener(TogglePanel);

        // The panel can be active in the scene before TogglePanel is ever called.
        // Make its entire visible rect consume pointer input immediately.
        EnsurePanelClickBlocker();
        ApplyConnectedHudBackdrop();
        BindOrBuildTabs(forceDefaultLayout: false);
        EnsureExpandUi();
        EnsureUndoFooter();
        EnsureTabInfo();
        WireTabButtons();
        displayedShiftInProgress = IsShiftInProgress;
        SelectTab(0);
        ApplyModeState();
    }

    void Update()
    {
        // Retry missing/destroyed references without scanning the scene every frame.
        if (Time.unscaledTime >= nextReferenceRefresh && (cachedHudTabs == null || cachedManagementScreen == null))
            RefreshNavigationReferences();
        if (!UIInputFocusGuard.IsTyping && !PauseMenuUI.IsOpen)
        {
            bool unifiedNavigation = cachedHudTabs != null;
            if (!unifiedNavigation && Input.GetKeyDown(KeyCode.Q)
                && !OnboardingTutorial.IsFeatureLocked(inventoryButton))
                TogglePanel();

            if (!unifiedNavigation && panel != null && panel.activeSelf)
                HandleNumberRowTabShortcut();
        }

        if (expansionConfirmRoot != null && expansionConfirmRoot.activeSelf
            && Input.GetKeyDown(KeyCode.Escape))
        {
            CancelFloorExpansion();
            PauseMenuUI.MarkEscapeHandled();
        }

        ApplyModeState();
        bool shiftInProgress = IsShiftInProgress;
        if (panel != null && panel.activeSelf && shiftInProgress != displayedShiftInProgress)
        {
            displayedShiftInProgress = shiftInProgress;
            RefreshAll();
        }
        RefreshExpandButton();

        int reached = MilestoneFeatures.HighestReachedNumberedStage();
        if (panel != null && panel.activeSelf && (reached != displayedMilestoneStage
            || displayedStationUnlockProgress != OnboardingTutorial.StationUnlockProgress))
            RefreshAll();
    }

    void RefreshNavigationReferences()
    {
        nextReferenceRefresh = Time.unscaledTime + 0.5f;
        if (cachedHudTabs == null)
            cachedHudTabs = FindFirstObjectByType<MainHudTabs>(FindObjectsInactive.Include);
        if (cachedManagementScreen == null)
            cachedManagementScreen = FindFirstObjectByType<ManagementScreenController>(FindObjectsInactive.Include);
    }

    void HandleNumberRowTabShortcut()
    {
        // 5 switches directly to the customer order board.
        if (Input.GetKeyDown(KeyCode.Alpha5) || Input.GetKeyDown(KeyCode.Keypad5)) return;
        int requestedPosition = -1;
        for (int i = 0; i < NumberRowTabKeys.Length; i++)
        {
            if (!Input.GetKeyDown(NumberRowTabKeys[i])) continue;
            requestedPosition = i;
            break;
        }
        if (requestedPosition < 0) return;

        int count = tabPanels != null && tabButtons != null
            ? Mathf.Min(Mathf.Min(tabPanels.Length, tabButtons.Length), NumberRowTabKeys.Length)
            : 0;
        if (requestedPosition >= count) return;

        int[] visualOrder = new int[count];
        for (int i = 0; i < count; i++)
            visualOrder[i] = i;
        System.Array.Sort(visualOrder, (a, b) => GetTabSiblingIndex(tabButtons[a])
            .CompareTo(GetTabSiblingIndex(tabButtons[b])));

        Button requestedButton = tabButtons[visualOrder[requestedPosition]];
        if (OnboardingTutorial.IsFeatureLocked(requestedButton)) return;
        SelectTab(visualOrder[requestedPosition]);
        Sfx.Play(SfxId.UiClick);
    }

    static int GetTabSiblingIndex(Button button) => button != null
        ? button.transform.GetSiblingIndex()
        : int.MaxValue;

    void ApplyModeState()
    {
        if (modeManager == null || panel == null) return;

        // Flow capture intentionally hides the management panel so world
        // stations can receive pointer input. That hidden panel must not make
        // the inventory controller switch out of Manage mode, or the flow
        // editor cancels itself on its next Update.
        if (ManagementModeController.Instance != null
            && ManagementModeController.Instance.IsCapturingFlow)
        {
            modeManager.SetMode(GameModeManager.Mode.Manage);
            return;
        }

        if (panel.activeSelf)
        {
            if (MainHudTabs.IsKitchenWorkspaceOpen)
            {
                modeManager.SetMode(GameModeManager.Mode.Manage);
                return;
            }
            var mgmt = cachedManagementScreen != null && cachedManagementScreen.gameObject.activeInHierarchy
                ? cachedManagementScreen : null;
            if (mgmt != null && mgmt.IsOpen) mgmt.Close();
            modeManager.SetMode(GameModeManager.Mode.Build);
        }
        else if (modeManager.CurrentMode == GameModeManager.Mode.Build
            || modeManager.CurrentMode == GameModeManager.Mode.Manage)
        {
            var mgmt = cachedManagementScreen != null && cachedManagementScreen.gameObject.activeInHierarchy
                ? cachedManagementScreen : null;
            if (mgmt == null || !mgmt.IsOpen)
                modeManager.SetMode(GameModeManager.Mode.Play);
        }
    }

    public void OpenPanel()
    {
        if (panel != null && !panel.activeSelf)
            TogglePanel();
    }

    public void TogglePanel()
    {
        if (!panel) return;
        bool opening = !panel.activeSelf;
        if (!opening && tabInfoUI != null)
            tabInfoUI.Close();
        Sfx.Play(opening ? SfxId.UiOpen : SfxId.UiClose);
        if (opening)
        {
            // Build and bind the page while hidden to prevent a blank/old-content
            // frame from appearing before RefreshAll completes.
            panel.SetActive(false);
            RefreshNavigationReferences();
            EnsurePanelClickBlocker();
            ApplyConnectedHudBackdrop();
            var mgmt = cachedManagementScreen != null && cachedManagementScreen.gameObject.activeInHierarchy
                ? cachedManagementScreen : null;
            if (mgmt != null && mgmt.IsOpen)
                mgmt.Close();
            BindOrBuildTabs(forceDefaultLayout: false);
            EnsureExpandUi();
            EnsureUndoFooter();
            EnsureTabInfo();
            WireTabButtons();
            SelectTab(activeTab);
            RefreshExpandButton();
            panel.SetActive(true);
        }
        else panel.SetActive(false);
    }

    public bool IsPanelOpen => panel != null && panel.activeSelf;

    internal bool TryGetStationsActionPosition(RectTransform targetCanvas, out Vector2 position)
    {
        position = default;
        if (!IsPanelOpen || targetCanvas == null) return false;
        RectTransform contentBox = panel.transform.Find(ContentBoxName) as RectTransform;
        Transform stations = contentBox != null ? contentBox.Find(StationsPanelName) : null;
        if (stations == null || !stations.gameObject.activeInHierarchy) return false;

        Vector3 footerTop = contentBox.TransformPoint(contentBox.rect.center.x,
            contentBox.rect.yMin + StationsActionFooterHeight + StationsActionBarLift, 0f);
        Canvas sourceCanvas = contentBox.GetComponentInParent<Canvas>();
        Canvas destinationCanvas = targetCanvas.GetComponentInParent<Canvas>();
        Camera sourceCamera = sourceCanvas != null && sourceCanvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? sourceCanvas.worldCamera : null;
        Camera destinationCamera = destinationCanvas != null && destinationCanvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? destinationCanvas.worldCamera : null;
        Vector2 screenPoint = RectTransformUtility.WorldToScreenPoint(sourceCamera, footerTop);
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                targetCanvas, screenPoint, destinationCamera, out Vector2 localPoint))
            return false;

        position = localPoint - new Vector2(targetCanvas.rect.center.x, targetCanvas.rect.yMax);
        return true;
    }

    /// <summary>Consumes clicks anywhere in the inventory panel's visible rect.</summary>
    void EnsurePanelClickBlocker()
    {
        if (panel == null) return;
        Image image = panel.GetComponent<Image>();
        if (image == null)
        {
            image = panel.AddComponent<Image>();
            image.color = Color.clear;
        }
        image.raycastTarget = true;
    }

    /// <summary>
    /// Keep the open build panel visually continuous with the connected top HUD.
    /// </summary>
    void ApplyConnectedHudBackdrop()
    {
        if (panel == null) return;

        var rootImage = panel.GetComponent<Image>();
        if (rootImage != null)
        {
            rootImage.color = Color.clear;
            rootImage.raycastTarget = true;
        }

        Transform contentBox = panel.transform.Find(ContentBoxName);
        var contentImage = contentBox != null ? contentBox.GetComponent<Image>() : null;
        if (contentImage != null)
        {
            contentImage.color = HudTabColors.Strip;
            contentImage.raycastTarget = true;
            if (contentImage.GetComponent<GameUIThemeStyled>() == null)
                contentImage.gameObject.AddComponent<GameUIThemeStyled>();
        }
    }

    /// <summary>Editor / runtime: create Inventory ContentBox + tabs under the panel.</summary>
    public void SetupSceneTabs(bool forceDefaultLayout = true)
    {
        BindOrBuildTabs(forceDefaultLayout);
        EnsureStationsScrollSetup();
        EnsureStationsGrid(forceDefaultLayout);
        EnsureExpandUi();
        EnsureUndoFooter();
        WireTabButtons();
        SelectTab(0);
    }

    public void SelectTab(int index)
    {
        BindOrBuildTabs(forceDefaultLayout: false);
        if (tabPanels == null || tabPanels.Length == 0) return;

        // Floor expansion is previewed and purchased directly in the world while
        // the Build screen is open. Keep the legacy serialized tab hidden.
        if (tabButtons != null)
        {
            for (int i = 0; i < tabButtons.Length; i++)
            {
                if (tabButtons[i] != null && tabButtons[i].gameObject.name == "Tab_Floor")
                    tabButtons[i].gameObject.SetActive(false);
            }
        }
        if (tabButtons != null && tabButtons.Length > 0 && tabButtons[0] != null)
            ConfigureInventoryTabLayout(tabButtons[0].transform.parent);

        // The old Floor index now resolves to Customize, preserving the visible
        // tab order for callers that still use the serialized tab index.
        int floorIndex = System.Array.FindIndex(tabPanels,
            p => p != null && p.name == FloorPanelName);
        int customizeIndex = System.Array.FindIndex(tabPanels,
            p => p != null && p.name == CustomizePanelName);
        if (index == floorIndex && customizeIndex >= 0) index = customizeIndex;
        activeTab = Mathf.Clamp(index, 0, tabPanels.Length - 1);
        for (int i = 0; i < tabPanels.Length; i++)
        {
            if (tabPanels[i] != null)
                tabPanels[i].SetActive(i == activeTab);
        }

        if (tabButtons != null)
        {
            for (int i = 0; i < tabButtons.Length; i++)
                HudTabColors.Apply(tabButtons[i], i == activeTab);
        }

        EnsureTabInfo();
        if (tabInfoUI != null)
            tabInfoUI.SetTab(tabPanels[activeTab]);
        EnsureUndoFooter();

        if (activeTab == 0)
            RefreshAll();
        RefreshExpandButton();
    }

    void EnsureTabInfo()
    {
        if (tabInfoUI != null || panel == null) return;
        Transform contentBox = panel.transform.Find(ContentBoxName);
        tabInfoUI = ManagementTabInfoUI.EnsureOn(contentBox != null ? contentBox : panel.transform);
        if (tabInfoUI != null)
            tabInfoUI.SetButtonPosition(new Vector2(-14f, -66f));
    }

    public void RefreshAll()
    {
        displayedStationUnlockProgress = OnboardingTutorial.StationUnlockProgress;
        if (!inventory || !contentParent) return;

        int signature = GetCardsSignature();
        if (cardsSnapshotValid && displayedCardsSignature == signature
            && displayedCardsParent == contentParent && HasDisplayedRows())
            return;

        EnsureStationsScrollSetup();
        EnsureStationsGrid();

        // Scroll setup can repair the authored hierarchy and replace Content.
        signature = GetCardsSignature();
        displayedCardRows.Clear();

        for (int i = contentParent.childCount - 1; i >= 0; i--)
        {
            var child = contentParent.GetChild(i);
            child.gameObject.SetActive(false);
            if (Application.isPlaying) child.SetParent(null, false);
            DestroyObject(child.gameObject);
        }

        bool squareCards = useSquareCards || rowPrefab == null
            || rowPrefab.GetComponent<InventoryItemCardUI>() != null;
        var shownFamilies = new HashSet<string>();
        var unlockedItems = new List<ItemDefinition>();
        var lockedItems = new List<ItemDefinition>();
        var orderedFamilies = new HashSet<string>();
        bool showMk2 = MilestoneFeatures.Mk2StationsUnlocked;
        foreach (var item in inventory.allItems)
        {
            if (item == null) continue;
            if (item.buildFunction == ItemDefinition.BuildFunction.CustomerDoor)
                continue;
            if (!showMk2 && item.IsTieredStation && item.stationMark >= 2)
                continue;

            if (squareCards && item.IsTieredStation)
            {
                if (!orderedFamilies.Add(item.stationFamily)) continue;
                ItemDefinition familyItem = item;
                foreach (ItemDefinition candidate in inventory.allItems)
                    if (candidate != null && candidate.IsTieredStation
                        && candidate.stationFamily == item.stationFamily && candidate.stationMark == 1)
                    { familyItem = candidate; break; }
                (IsMilestoneStationLocked(familyItem) ? lockedItems : unlockedItems).Add(familyItem);
            }
            else if (squareCards)
                (IsMilestoneStationLocked(item) ? lockedItems : unlockedItems).Add(item);
            else
                (IsMilestoneStationLocked(item) ? lockedItems : unlockedItems).Add(item);
        }

        var displayItems = new List<ItemDefinition>(unlockedItems.Count + lockedItems.Count);
        displayItems.AddRange(unlockedItems);
        displayItems.AddRange(lockedItems);
        var originalOrder = new Dictionary<ItemDefinition, int>();
        for (int i = 0; i < displayItems.Count; i++)
            originalOrder[displayItems[i]] = i;
        displayItems.Sort((a, b) =>
        {
            int order = StationCardOrder(a).CompareTo(StationCardOrder(b));
            return order != 0 ? order : originalOrder[a].CompareTo(originalOrder[b]);
        });

        shownFamilies.Clear();
        for (int i = 0; i < displayItems.Count; i++)
        {
            ItemDefinition item = displayItems[i];
            if (squareCards && item.IsTieredStation)
            {
                if (!shownFamilies.Add(item.stationFamily)) continue;
                CreateStationFamilyCard(item.stationFamily);
            }
            else if (squareCards)
                CreateSquareCard(item);
            else
                CreateLegacyRow(item);
        }

        if (contentParent is RectTransform contentRt)
            LayoutRebuilder.ForceRebuildLayoutImmediate(contentRt);

        var sr = contentParent.GetComponentInParent<ScrollRect>();
        if (sr != null)
            sr.normalizedPosition = new Vector2(0f, 1f);

        displayedMilestoneStage = MilestoneFeatures.HighestReachedNumberedStage();

        // Inventory cards are rebuilt at runtime. Apply their one final appearance now,
        // after layout has its real dimensions, so there is no unstyled frame or delayed
        // second theme pass when returning to this tab.
        GameUITheme.ApplyTo(transform);
        displayedCardsSignature = signature;
        displayedCardsParent = contentParent;
        for (int i = 0; i < contentParent.childCount; i++)
            displayedCardRows.Add(contentParent.GetChild(i).gameObject);
        cardsSnapshotValid = true;
    }

    static int StationCardOrder(ItemDefinition item)
    {
        string name = item.IsTieredStation ? item.stationFamily : item.itemName;
        switch (name)
        {
            case "Freezer": return 0;
            case "Pantry": return 1;
            case "Assembly Station": return 2;
            case "Grill": return 3;
            case "Fryer": return 4;
            case "Cutting Station": return 5;
            case "Shake Station": return 6;
            case "Register": return 7;
            case "Pickup Station": return 8;
            default: return 9;
        }
    }

    bool HasDisplayedRows()
    {
        if (contentParent.childCount != displayedCardRows.Count) return false;
        for (int i = 0; i < displayedCardRows.Count; i++)
            if (displayedCardRows[i] == null || displayedCardRows[i].transform.parent != contentParent)
                return false;
        return true;
    }

    int GetCardsSignature()
    {
        // Reopening an unchanged shop must not destroy its cards, re-render
        // previews, reset the scroll position, or re-theme the whole menu.
        unchecked
        {
            int value = inventory.GetInstanceID();
            value = value * 31 + (rowPrefab != null ? rowPrefab.GetInstanceID() : 0);
            value = value * 31 + (useSquareCards ? 1 : 0);
            value = value * 31 + (useSceneGridLayout ? 1 : 0);
            value = value * 31 + cardSpacing.GetHashCode();
            value = value * 31 + (IsShiftInProgress ? 1 : 0);
            value = value * 31 + OnboardingTutorial.StationUnlockProgress;
            value = value * 31 + (MilestoneProgressManager.Instance != null
                ? MilestoneProgressManager.Instance.CompletedMilestoneCount : 0);
            value = value * 31 + MilestoneFeatures.HighestReachedNumberedStage();
            var viewport = contentParent.parent as RectTransform;
            value = value * 31 + (viewport != null ? Mathf.RoundToInt(viewport.rect.width) : 0);
            foreach (ItemDefinition item in inventory.allItems)
            {
                value = value * 31 + (item != null ? item.GetInstanceID() : 0);
                if (item == null) continue;
                value = value * 31 + inventory.GetCount(item);
                value = value * 31 + inventory.GetAcquiredCount(item);
                value = value * 31 + (OnboardingTutorial.ShouldHighlightInventoryItem(item) ? 1 : 0);
                value = value * 31 + (IsMilestoneStationLocked(item) ? 1 : 0);
                value = value * 31 + item.price;
                value = value * 31 + (item.prefab != null ? item.prefab.GetInstanceID() : 0);
                value = value * 31 + (item.previewIcon != null ? item.previewIcon.GetInstanceID() : 0);
                value = value * 31 + item.placementScale.GetHashCode();
                value = value * 31 + (item.itemName != null ? item.itemName.GetHashCode() : 0);
                value = value * 31 + (item.stationFamily != null ? item.stationFamily.GetHashCode() : 0);
                value = value * 31 + item.stationMark;
                value = value * 31 + (int)item.buildFunction;
                value = value * 31 + (int)item.placementSurface;
            }
            return value;
        }
    }

    public void OpenBuildPage()
    {
        OpenPanel();
        if (activeTab != 0)
            SelectTab(0);
    }

    /// <summary>Editor / runtime: configure the stations Content as a 3-column grid.</summary>
    public void SetupStationsGrid(bool forceDefaultLayout = true)
    {
        EnsureStationsScrollSetup();
        EnsureStationsGrid(forceDefaultLayout);
    }

    /// <summary>
    /// Repair Scroll View hierarchy so Content lives under Viewport and gets clipped.
    /// </summary>
    public void EnsureStationsScrollSetup()
    {
        if (panel == null && contentParent == null) return;

        RectTransform scroll = null;
        if (contentParent != null)
            scroll = contentParent.GetComponentInParent<ScrollRect>()?.transform as RectTransform;

        if (scroll == null && panel != null)
        {
            scroll = panel.transform.Find(ContentBoxName + "/" + StationsPanelName + "/Scroll View") as RectTransform
                ?? panel.transform.Find(StationsPanelName + "/Scroll View") as RectTransform
                ?? panel.transform.Find("Scroll View") as RectTransform;
        }

        if (scroll == null) return;

        // Keep the scroll target for pointer input without drawing a panel fill.
        var scrollImage = scroll.GetComponent<Image>();
        if (scrollImage != null)
        {
            scrollImage.color = Color.clear;
            scrollImage.raycastTarget = true;
            if (scrollImage.GetComponent<GameUIThemeStyled>() == null)
                scrollImage.gameObject.AddComponent<GameUIThemeStyled>();
        }

        var scrollRect = scroll.GetComponent<ScrollRect>();
        if (scrollRect == null)
            scrollRect = scroll.gameObject.AddComponent<ScrollRect>();

        // Viewport must fill the scroll view and clip children.
        Transform viewportT = scroll.Find("Viewport");
        if (viewportT == null)
        {
            var vpGo = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D));
            viewportT = vpGo.transform;
            viewportT.SetParent(scroll, false);
        }

        var viewport = viewportT as RectTransform;
        StretchFull(viewport);
        viewport.offsetMin = Vector2.zero;
        viewport.offsetMax = Vector2.zero;

        // Prefer RectMask2D — Mask + near-zero alpha (or missing sprite) can hide all children.
        var legacyMask = viewportT.GetComponent<Mask>();
        if (legacyMask != null)
            DestroyObject(legacyMask);

        if (viewportT.GetComponent<RectMask2D>() == null)
            viewportT.gameObject.AddComponent<RectMask2D>();

        var vpImage = viewportT.GetComponent<Image>();
        if (vpImage == null) vpImage = viewportT.gameObject.AddComponent<Image>();
        // RectMask2D does not need a stencil sprite; keep a transparent raycast target.
        vpImage.color = new Color(1f, 1f, 1f, 0f);
        vpImage.raycastTarget = true;
        if (vpImage.GetComponent<GameUIThemeStyled>() == null)
            vpImage.gameObject.AddComponent<GameUIThemeStyled>();

        // Content must be a child of Viewport.
        RectTransform content = null;
        if (contentParent != null)
            content = contentParent as RectTransform;
        if (content == null)
            content = viewport.Find("Content") as RectTransform;
        if (content == null)
            content = scroll.Find("Content") as RectTransform;

        if (content == null)
        {
            var contentGo = new GameObject("Content", typeof(RectTransform));
            content = contentGo.transform as RectTransform;
            content.SetParent(viewport, false);
        }

        if (content.parent != viewport)
            content.SetParent(viewport, false);

        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.anchoredPosition = Vector2.zero;
        // Width follows viewport; height comes from ContentSizeFitter + grid.
        content.sizeDelta = new Vector2(0f, Mathf.Max(content.sizeDelta.y, 1f));
        content.localScale = Vector3.one;
        contentParent = content;

        scrollRect.content = content;
        scrollRect.viewport = viewport;
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        GameUITheme.ConfigureScroll(scrollRect);

        // Keep scroll view filling the stations panel.
        if (scroll.parent != null && scroll.parent.name == StationsPanelName)
        {
            StretchFull(scroll);
            scroll.offsetMin = Vector2.zero;
            scroll.offsetMax = Vector2.zero;
        }
    }

    void EnsureStationsGrid(bool forceDefaultLayout = false)
    {
        if (contentParent == null) return;

        var vertical = contentParent.GetComponent<VerticalLayoutGroup>();
        if (vertical != null)
        {
            vertical.enabled = false;
            DestroyObject(vertical);
        }

        var grid = contentParent.GetComponent<GridLayoutGroup>();
        bool created = grid == null;
        if (created)
            grid = contentParent.gameObject.AddComponent<GridLayoutGroup>();

        float viewportWidth = 560f;
        var scrollRect = contentParent.GetComponentInParent<ScrollRect>();
        if (scrollRect != null && scrollRect.viewport != null)
            viewportWidth = Mathf.Max(120f, scrollRect.viewport.rect.width);

        // Fit three columns inside the viewport with padding and two gaps.
        float pad = 24f;
        float gap = cardSpacing.x;
        float cellW = Mathf.Floor((viewportWidth - pad - gap * 2f) / 3f);
        cellW = Mathf.Clamp(cellW, 100f, 190f);
        // Three columns reduce width, but the title, optional MK selector, preview,
        // and footer still need the original vertical space.
        float cellH = 250f;

        if (forceDefaultLayout || !useSceneGridLayout || created)
        {
            grid.cellSize = new Vector2(cellW, cellH);
            grid.spacing = cardSpacing;
            grid.startCorner = GridLayoutGroup.Corner.UpperLeft;
            grid.startAxis = GridLayoutGroup.Axis.Horizontal;
            grid.childAlignment = TextAnchor.UpperCenter;
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 3;
            grid.padding = new RectOffset(12, 12, 12, 12);
            cardCellSize = grid.cellSize;
        }
        else
        {
            // Preserve the card proportions while always fitting three columns.
            grid.cellSize = new Vector2(cellW, cellH);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 3;
        }

        var fitter = contentParent.GetComponent<ContentSizeFitter>();
        if (fitter == null)
            fitter = contentParent.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
    }

    void CreateSquareCard(ItemDefinition item)
    {
        InventoryItemCardUI card = null;
        if (rowPrefab != null && rowPrefab.GetComponent<InventoryItemCardUI>() != null)
        {
            card = Object.Instantiate(rowPrefab, contentParent).GetComponent<InventoryItemCardUI>();
            card.gameObject.SetActive(true);
        }
        else
        {
            card = InventoryItemCardBuilder.Create(contentParent);
        }

        ItemDefinition captured = item;
        card.SetInventory(inventory);
        card.Bind(
            captured,
            inventory.GetAcquiredCount(captured),
            onSelect: () =>
            {
                BeginItemPlacement(captured);
            },
            onBuy: () =>
            {
                bool bought = inventory.PurchaseOne(captured);
                if (bought)
                {
                    card.SetPrice(inventory.GetPurchasePrice(captured));
                    card.SetOwnedCount(inventory.GetAcquiredCount(captured));
                    card.SetTutorialHighlight(OnboardingTutorial.ShouldHighlightInventoryItem(captured),
                        inventory.GetCount(captured), inventory.GetAcquiredCount(captured));
                    Sfx.Play(SfxId.Purchase);
                    BeginItemPlacement(captured);
                }
                else
                    Sfx.Play(SfxId.UiError);
            },
            displayPrice: inventory.GetPurchasePrice(captured));
        card.SetOwnedCount(inventory.GetAcquiredCount(captured));
        card.SetTutorialHighlight(OnboardingTutorial.ShouldHighlightInventoryItem(captured),
            inventory.GetCount(captured), inventory.GetAcquiredCount(captured));
        card.SetTutorialLocked(IsMilestoneStationLocked(captured));
        card.SetDesignLocked(IsShiftInProgress);
        if (OnboardingTutorial.ShouldHighlightInventoryItem(captured))
            card.transform.SetAsFirstSibling();
    }

    void CreateStationFamilyCard(string family)
    {
        ItemDefinition mk1 = null;
        ItemDefinition mk2 = null;
        foreach (ItemDefinition candidate in inventory.allItems)
        {
            if (candidate == null || !candidate.IsTieredStation
                || candidate.stationFamily != family) continue;
            if (candidate.stationMark == 1) mk1 = candidate;
            else if (candidate.stationMark == 2) mk2 = candidate;
        }
        if (mk1 == null && mk2 == null) return;

        InventoryItemCardUI card = rowPrefab != null
            && rowPrefab.GetComponent<InventoryItemCardUI>() != null
            ? Object.Instantiate(rowPrefab, contentParent).GetComponent<InventoryItemCardUI>()
            : InventoryItemCardBuilder.Create(contentParent);
        card.gameObject.SetActive(true);
        card.SetInventory(inventory);

        ItemDefinition selected = mk1 != null ? mk1 : mk2;
        System.Action refresh = null;
        refresh = () =>
        {
            ItemDefinition active = selected;
            bool shakeStationLocked = family == "Shake Station"
                && !MilestoneFeatures.HasReached(MilestoneFeatures.RestaurantBasics);
            bool mk2Unlocked = MilestoneFeatures.Mk2StationsUnlocked;
            card.SetTutorialLocked(false);
            card.Bind(active, inventory.GetAcquiredCount(active),
                onSelect: () => BeginItemPlacement(active),
                onBuy: () =>
                {
                    if (!inventory.PurchaseOne(active))
                    {
                        Sfx.Play(SfxId.UiError);
                        return;
                    }
                    Sfx.Play(SfxId.Purchase);
                    refresh();
                    BeginItemPlacement(active);
                },
                displayPrice: inventory.GetPurchasePrice(active));
            card.SetDisplayName(family);
            card.SetOwnedCount(inventory.GetStationFamilyAcquiredCount(active));
            card.SetTutorialHighlight(OnboardingTutorial.ShouldHighlightInventoryItem(active),
                inventory.GetCount(active), inventory.GetAcquiredCount(active));
            card.SetTutorialLocked(IsMilestoneStationLocked(active));
            card.ConfigureMarkSelector(mk1 != null,
                mk2 != null && mk2Unlocked, active.stationMark, mark =>
            {
                selected = mark == 2 ? mk2 : mk1;
                if (selected != null) refresh();
            }, mark1Locked: shakeStationLocked);
            card.SetDesignLocked(IsShiftInProgress);
        };
        refresh();

        if (OnboardingTutorial.ShouldHighlightInventoryItem(selected))
            card.transform.SetAsFirstSibling();
    }

    static bool IsMilestoneStationLocked(ItemDefinition item)
    {
        return item != null && (OnboardingTutorial.IsStationLocked(item)
            || (item.IsTieredStation && item.stationMark >= 2
                && !MilestoneFeatures.Mk2StationsUnlocked)
            || (item.IsTieredStation && item.stationFamily == "Shake Station"
                && item.stationMark == 1
                && !MilestoneFeatures.HasReached(MilestoneFeatures.RestaurantBasics)));
    }

    static bool IsShiftInProgress => GameTimeManager.Instance != null
        && GameTimeManager.Instance.IsShiftInProgress;

    static bool IsBuildLocked() => IsShiftInProgress && !ShiftPlanningUI.IsPlanning;

    void CreateLegacyRow(ItemDefinition item)
    {
        var row = Instantiate(rowPrefab, contentParent);

        var nameButton = row.transform.Find("NameButton").GetComponent<Button>();
        var nameText = row.transform.Find("NameButton").GetComponentInChildren<TextMeshProUGUI>(true);
        var qtyText = row.transform.Find("QtyBack/QtyText").GetComponent<TextMeshProUGUI>();
        var buyButton = row.transform.Find("BuyButton").GetComponent<Button>();
        var priceText = row.transform.Find("PriceBack/Price").GetComponent<TextMeshProUGUI>();

        nameText.text = item.itemName;
        int owned = inventory.GetAcquiredCount(item);
        qtyText.text = owned.ToString();
        int price = inventory.GetPurchasePrice(item);
        bool atUniquePlacementLimit = inventory.IsAtUniquePlacementLimit(item);
        bool tutorialLocked = IsMilestoneStationLocked(item);
        bool canPlace = inventory.GetCount(item) > 0;
        priceText.text = tutorialLocked ? "LOCKED" : canPlace ? "PLACE" : atUniquePlacementLimit
            ? "MAX"
            : price <= 0 ? "FREE" : "$" + price;
        buyButton.interactable = !tutorialLocked && (canPlace || !atUniquePlacementLimit);
        nameButton.interactable = !tutorialLocked;

        ItemDefinition captured = item;
        nameButton.onClick.AddListener(() =>
        {
            BeginItemPlacement(captured);
        });

        buyButton.onClick.AddListener(() =>
        {
            if (inventory.GetCount(captured) > 0)
            {
                BeginItemPlacement(captured);
                return;
            }
            bool bought = inventory.PurchaseOne(captured);
            if (bought)
            {
                int nextOwned = inventory.GetAcquiredCount(captured);
                qtyText.text = nextOwned.ToString();
                int nextPrice = inventory.GetPurchasePrice(captured);
                bool atUniquePlacementLimit = inventory.IsAtUniquePlacementLimit(captured);
                bool hasUnplaced = inventory.GetCount(captured) > 0;
                priceText.text = hasUnplaced ? "PLACE" : atUniquePlacementLimit ? "MAX"
                    : nextPrice <= 0 ? "FREE" : "$" + nextPrice;
                buyButton.interactable = hasUnplaced || !atUniquePlacementLimit;
                Sfx.Play(SfxId.Purchase);
                BeginItemPlacement(captured);
            }
            else
                Sfx.Play(SfxId.UiError);
        });
    }

    void BeginItemPlacement(ItemDefinition item)
    {
        if (IsShiftInProgress || item == null || inventory == null || inventory.GetCount(item) <= 0)
        {
            Sfx.Play(SfxId.UiError);
            return;
        }
        inventory.SelectItem(item);
        var placer = FindFirstObjectByType<BuildPlacer>();
        if (placer != null) placer.BeginPlacement(item);
    }

    /// <summary>
    /// Starts placement of the station that should produce an input preview or
    /// consume an output preview. A matching production recipe is applied after
    /// placement when the selected station supports recipes.
    /// </summary>
    public void PlaceRecommendedStationForPreview(ItemDefinition previewItem, bool isInput)
    {
        if (previewItem == null || inventory == null || IsBuildLocked())
        {
            Sfx.Play(SfxId.UiError);
            return;
        }

        ProductionManager production = ProductionManager.Instance;
        CustomerOrderConfig config = production != null ? production.orderConfig : null;
        if (config == null)
        {
            Sfx.Play(SfxId.UiError);
            return;
        }

        StationType? recommendedType = null;
        ItemDefinition recipeOutput = null;
        ItemDefinition supplyItem = null;
        bool placePickup = false;

        if (isInput)
        {
            recommendedType = config.GetVendorSupplyStation(previewItem);
            if (recommendedType.HasValue)
                supplyItem = previewItem;
            else
            {
                RecipeGraphNodeDefinition producer = FindRecipeProducing(config, previewItem);
                if (producer != null)
                {
                    recommendedType = producer.stationType;
                    recipeOutput = producer.output;
                }
            }
        }
        else
        {
            RecipeGraphNodeDefinition consumer = FindRecipeConsuming(config, previewItem);
            if (consumer != null)
            {
                recommendedType = consumer.stationType;
                recipeOutput = consumer.output;
            }
            else
                placePickup = true;
        }

        ItemDefinition stationItem = FindRecommendedStationItem(recommendedType, placePickup, recipeOutput);
        if (stationItem == null)
        {
            Sfx.Play(SfxId.UiError);
            return;
        }

        BuildPlacer placer = FindFirstObjectByType<BuildPlacer>();
        if (placer == null)
        {
            Sfx.Play(SfxId.UiError);
            return;
        }

        OpenBuildPage();
        if (modeManager != null)
            modeManager.SetMode(GameModeManager.Mode.Manage);

        bool purchased = false;
        if (inventory.GetCount(stationItem) <= 0)
        {
            if (!inventory.PurchaseOne(stationItem))
            {
                Sfx.Play(SfxId.UiError);
                return;
            }
            purchased = true;
            Sfx.Play(SfxId.Purchase);
            RefreshAll();
        }

        inventory.SelectItem(stationItem);
        placer.BeginRecommendedPlacement(stationItem, recipeOutput, supplyItem);
        if (!placer.IsPlacing)
        {
            // Keep a successful purchase available in the build inventory if
            // placement could not start, matching the station-card workflow.
            if (!purchased) Sfx.Play(SfxId.UiError);
            return;
        }
    }

    static RecipeGraphNodeDefinition FindRecipeProducing(CustomerOrderConfig config, ItemDefinition item)
    {
        IReadOnlyList<RecipeGraphNodeDefinition> recipes = config != null
            ? config.GetProductionRecipes() : null;
        if (recipes == null) return null;
        for (int i = 0; i < recipes.Count; i++)
            if (recipes[i] != null && recipes[i].output == item
                && IsProductionRecipeAvailable(config, recipes[i]))
                return recipes[i];
        return null;
    }

    static RecipeGraphNodeDefinition FindRecipeConsuming(CustomerOrderConfig config, ItemDefinition item)
    {
        IReadOnlyList<RecipeGraphNodeDefinition> recipes = config != null
            ? config.GetProductionRecipes() : null;
        if (recipes == null) return null;
        for (int i = 0; i < recipes.Count; i++)
        {
            RecipeGraphNodeDefinition recipe = recipes[i];
            if (recipe?.inputs == null || !IsProductionRecipeAvailable(config, recipe)) continue;
            for (int inputIndex = 0; inputIndex < recipe.inputs.Count; inputIndex++)
                if (recipe.inputs[inputIndex] != null && recipe.inputs[inputIndex].item == item)
                    return recipe;
        }
        return null;
    }

    static bool IsProductionRecipeAvailable(CustomerOrderConfig config, RecipeGraphNodeDefinition recipe)
    {
        if (config == null || recipe == null || recipe.output == null) return false;
        switch (recipe.stationType)
        {
            case StationType.Assembly: return config.GetAssemblyRecipe(recipe.output) != null;
            case StationType.Grill: return config.GetGrillRecipe(recipe.output) != null;
            case StationType.Fryer: return config.GetFryerRecipe(recipe.output) != null;
            case StationType.Cutting: return config.GetCuttingRecipe(recipe.output) != null;
            case StationType.Drink: return true;
            default: return false;
        }
    }

    ItemDefinition FindRecommendedStationItem(StationType? stationType, bool pickup,
        ItemDefinition recipeOutput)
    {
        if (inventory == null || inventory.allItems == null) return null;
        bool recipeNeedsMk2 = stationType == StationType.Assembly && recipeOutput != null
            && ProductionManager.Instance?.orderConfig?.GetAssemblyRecipe(recipeOutput)?.RequiresMk2 == true;
        ItemDefinition best = null;
        int bestStockPenalty = int.MaxValue;
        int bestTierPenalty = int.MaxValue;
        int bestPrice = int.MaxValue;

        foreach (ItemDefinition candidate in inventory.allItems)
        {
            if (candidate?.prefab == null || IsMilestoneStationLocked(candidate)) continue;
            bool matches = pickup
                ? candidate.prefab.GetComponentInChildren<HeatLampStation>(true) != null
                : stationType.HasValue && PrefabHasStationType(candidate.prefab, stationType.Value);
            if (!matches) continue;

            int stockPenalty = inventory.GetCount(candidate) > 0 ? 0 : 1;
            if (stockPenalty > 0 && !inventory.CanPurchase(candidate)) continue;
            int tierPenalty = recipeNeedsMk2
                ? (candidate.stationMark >= 2 ? 0 : 1)
                : (candidate.stationMark <= 1 ? 0 : 1);
            if (recipeNeedsMk2 && candidate.stationMark < 2) continue;
            int price = inventory.GetPurchasePrice(candidate);
            if (stockPenalty < bestStockPenalty
                || (stockPenalty == bestStockPenalty && tierPenalty < bestTierPenalty)
                || (stockPenalty == bestStockPenalty && tierPenalty == bestTierPenalty && price < bestPrice))
            {
                best = candidate;
                bestStockPenalty = stockPenalty;
                bestTierPenalty = tierPenalty;
                bestPrice = price;
            }
        }
        return best;
    }

    static bool PrefabHasStationType(GameObject prefab, StationType type)
    {
        if (prefab == null) return false;
        switch (type)
        {
            case StationType.Freezer: return prefab.GetComponentInChildren<FreezerStation>(true) != null;
            case StationType.Grill: return prefab.GetComponentInChildren<GrillStation>(true) != null;
            case StationType.Pantry: return prefab.GetComponentInChildren<PantryStation>(true) != null;
            case StationType.Assembly: return prefab.GetComponentInChildren<AssemblyStation>(true) != null;
            case StationType.Fryer: return prefab.GetComponentInChildren<FryerStation>(true) != null;
            case StationType.Drink: return prefab.GetComponentInChildren<DrinkStation>(true) != null;
            case StationType.Cutting: return prefab.GetComponentInChildren<CuttingStation>(true) != null;
            default: return false;
        }
    }

    void BindOrBuildTabs(bool forceDefaultLayout)
    {
        if (panel == null) return;
        if (Application.isPlaying && !forceDefaultLayout && boundTabsPanel == panel
            && tabButtons != null && tabButtons.Length == 3
            && tabPanels != null && tabPanels.Length == 3
            && tabButtons[0] != null && tabButtons[1] != null && tabButtons[2] != null
            && tabPanels[0] != null && tabPanels[1] != null && tabPanels[2] != null
            && contentParent != null)
            return;
        RemoveLegacyCustomerManagement();

        if (TryBindExistingTabs() && useSceneLayout && !forceDefaultLayout)
        {
            ApplyConnectedHudBackdrop();
            KeepPanelsBelowTabBar();
            boundTabsPanel = panel;
            return;
        }

        BuildTabsHierarchy(forceDefaultLayout || !useSceneLayout);
        TryBindExistingTabs();
        ApplyConnectedHudBackdrop();
        KeepPanelsBelowTabBar();
        boundTabsPanel = panel;
    }

    void KeepPanelsBelowTabBar()
    {
        if (panel == null) return;
        Transform contentBox = panel.transform.Find(ContentBoxName);
        if (contentBox == null) return;

        MainHudTabs unifiedNavigation = cachedHudTabs != null
            ? cachedHudTabs : FindFirstObjectByType<MainHudTabs>(FindObjectsInactive.Include);
        bool hasUnifiedNavigation = unifiedNavigation != null;
        float reserved = 128f;
        var tabBar = contentBox.Find(TabBarName) as RectTransform;
        RectTransform contentRect = contentBox as RectTransform;
        RectTransform sharedTabs = hasUnifiedNavigation ? unifiedNavigation.WorkspaceTabsRect : null;
        if (hasUnifiedNavigation && sharedTabs != null && contentRect != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(sharedTabs);
            Vector3[] corners = new Vector3[4];
            sharedTabs.GetWorldCorners(corners);
            float scaleY = Mathf.Max(0.0001f, Mathf.Abs(contentRect.lossyScale.y));
            reserved = contentRect.rect.yMax - contentRect.InverseTransformPoint(corners[0]).y
                + 6f / scaleY;
        }
        else if (!hasUnifiedNavigation && tabBar != null && contentRect != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(tabBar);
            float buttonBottom = float.PositiveInfinity;
            if (tabButtons != null)
            {
                foreach (Button button in tabButtons)
                {
                    if (button == null || !button.gameObject.activeInHierarchy) continue;
                    RectTransform buttonRect = button.transform as RectTransform;
                    if (buttonRect == null) continue;
                    Vector3[] corners = new Vector3[4];
                    buttonRect.GetWorldCorners(corners);
                    buttonBottom = Mathf.Min(buttonBottom,
                        contentRect.InverseTransformPoint(corners[0]).y,
                        contentRect.InverseTransformPoint(corners[3]).y);
                }
            }

            if (!float.IsPositiveInfinity(buttonBottom))
            {
                float scaleY = Mathf.Max(0.0001f, Mathf.Abs(contentRect.lossyScale.y));
                reserved = contentRect.rect.yMax - buttonBottom + 6f / scaleY;
            }
        }

        RectTransform stationsPage = contentBox.Find(StationsPanelName) as RectTransform;
        ClearTabBar(stationsPage, reserved);
        if (stationsPage != null && stationsPage.offsetMin.y != StationsActionFooterHeight)
            stationsPage.offsetMin = new Vector2(stationsPage.offsetMin.x, StationsActionFooterHeight);
        ClearTabBar(contentBox.Find(FloorPanelName) as RectTransform, reserved);
        ClearTabBar(contentBox.Find(CustomizePanelName) as RectTransform, reserved);
    }

    static void ClearTabBar(RectTransform page, float topInset)
    {
        if (page == null) return;
        Vector2 max = page.offsetMax;
        max.y = -topInset;
        if (page.offsetMax != max) page.offsetMax = max;
    }

    bool TryBindExistingTabs()
    {
        if (panel == null) return false;

        var contentBox = panel.transform.Find(ContentBoxName);
        if (contentBox == null) return false;

        var tabBar = contentBox.Find(TabBarName);
        var stationsPanel = contentBox.Find(StationsPanelName);
        var floorPanel = contentBox.Find(FloorPanelName);
        var customizePanel = contentBox.Find(CustomizePanelName);
        if (tabBar == null || stationsPanel == null || floorPanel == null || customizePanel == null)
            return false;

        var stationsTab = tabBar.Find("Tab_Stations")?.GetComponent<Button>();
        var floorTab = tabBar.Find("Tab_Floor")?.GetComponent<Button>();
        var customizeTab = tabBar.Find("Tab_Customize")?.GetComponent<Button>();
        if (stationsTab == null || floorTab == null || customizeTab == null)
            return false;

        tabButtons = new[] { stationsTab, floorTab, customizeTab };
        tabPanels = new[] { stationsPanel.gameObject, floorPanel.gameObject, customizePanel.gameObject };
        HudTabColors.ConfigureTabGroup(tabBar, tabButtons);
        ConfigureInventoryTabLayout(tabBar);
        floorContentParent = floorPanel.Find("FloorContent") ?? floorPanel;

        if (customizePanel.GetComponent<StoreAppearanceUI>() == null)
            customizePanel.gameObject.AddComponent<StoreAppearanceUI>();

        var scrollContent = stationsPanel.Find("Scroll View/Viewport/Content")
            ?? stationsPanel.Find("Scroll View/Content");
        if (scrollContent != null)
            contentParent = scrollContent;

        return true;
    }

    /// <summary>
    /// Keep the build sub-tab row on the same footprint as the primary Build and
    /// Business row. The shared tab styling supplies colors and typography, but
    /// its generic 260x48 footprint is too tall and leaves the two visible build
    /// tabs at a different width from the primary pair.
    /// </summary>
    void ConfigureInventoryTabLayout(Transform tabBar)
    {
        if (tabBar == null) return;

        var layout = tabBar.GetComponent<HorizontalLayoutGroup>();
        if (layout == null) layout = tabBar.gameObject.AddComponent<HorizontalLayoutGroup>();

        // Match the Business submenu: 40px tab rows with no extra vertical
        // padding, a 10px horizontal gap, and 8px outer horizontal padding.
        layout.padding = new RectOffset(8, 8, 0, 0);
        layout.spacing = 10f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        var tabRect = tabBar as RectTransform;
        var parentRect = tabRect != null ? tabRect.parent as RectTransform : null;
        var mainHud = FindFirstObjectByType<MainHudTabs>(FindObjectsInactive.Include);
        var mainRect = mainHud != null ? mainHud.transform as RectTransform : null;
        if (tabRect != null)
            tabRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, HudTabColors.SharedTabHeight);
        if (tabRect != null && parentRect != null && mainRect != null)
        {
            RectTransform primaryBuildTab = mainHud.InventoryTabTransform as RectTransform;
            if (primaryBuildTab != null)
                AlignSubTabBar(tabRect, parentRect, mainRect, primaryBuildTab, layout, 6f);
        }

        int visibleCount = 0;
        if (tabButtons != null)
        {
            foreach (var button in tabButtons)
                if (button != null && button.gameObject.activeSelf)
                    visibleCount++;
        }
        if (visibleCount == 0) visibleCount = tabButtons != null ? tabButtons.Length : 0;

        float availableWidth = tabRect != null
            ? tabRect.rect.width - layout.padding.horizontal - layout.spacing * Mathf.Max(0, visibleCount - 1)
            : 0f;
        float tabWidth = visibleCount > 0 ? Mathf.Max(0f, availableWidth / visibleCount) : HudTabColors.SharedTabWidth;
        if (tabButtons != null)
        {
            foreach (var button in tabButtons)
            {
                SetInventoryTabSize(button, tabWidth, 40f);
                var label = button != null ? button.GetComponentInChildren<TextMeshProUGUI>(true) : null;
                if (label != null)
                {
                    label.enableAutoSizing = true;
                    label.fontSizeMin = 14f;
                    label.fontSizeMax = 20f;
                    label.fontSize = 20f;
                    label.textWrappingMode = TextWrappingModes.NoWrap;
                    label.overflowMode = TextOverflowModes.Truncate;
                }
            }
        }

        if (tabRect != null)
            LayoutRebuilder.ForceRebuildLayoutImmediate(tabRect);
    }

    static void AlignSubTabBar(RectTransform tabRect, RectTransform parentRect,
        RectTransform rowWidthSource, RectTransform primaryTab, HorizontalLayoutGroup layout, float gap)
    {
        Vector3[] primaryCorners = new Vector3[4];
        Vector3[] rowCorners = new Vector3[4];
        primaryTab.GetWorldCorners(primaryCorners);
        rowWidthSource.GetWorldCorners(rowCorners);
        Vector3 bottomCenter = (primaryCorners[0] + primaryCorners[3]) * 0.5f;
        Vector3 rowCenter = (rowCorners[0] + rowCorners[3] + rowCorners[1] + rowCorners[2]) * 0.25f;
        Vector3 localBottom = parentRect.InverseTransformPoint(bottomCenter);
        Vector3 localCenter = parentRect.InverseTransformPoint(rowCenter);
        float scaleX = Mathf.Abs(parentRect.lossyScale.x);
        float scaleY = Mathf.Abs(parentRect.lossyScale.y);
        if (scaleX < 0.0001f || scaleY < 0.0001f) return;

        var sourceLayout = rowWidthSource.GetComponent<HorizontalLayoutGroup>();
        float outerPadding = sourceLayout != null ? sourceLayout.padding.horizontal : 0f;
        float width = Mathf.Max(0f, Vector3.Distance(rowCorners[0], rowCorners[3])
            - outerPadding * Mathf.Abs(rowWidthSource.lossyScale.x)) / scaleX;
        float height = tabRect.rect.height > 1f ? tabRect.rect.height : tabRect.sizeDelta.y;
        tabRect.anchorMin = new Vector2(0.5f, 1f);
        tabRect.anchorMax = new Vector2(0.5f, 1f);
        tabRect.pivot = new Vector2(0.5f, 1f);
        tabRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
            width + (layout != null ? layout.padding.horizontal : 0f));
        tabRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
        tabRect.anchoredPosition = new Vector2(localCenter.x - parentRect.rect.center.x,
            localBottom.y - gap / scaleY - parentRect.rect.yMax);
    }

    static void SetInventoryTabSize(Button button, float width, float height)
    {
        if (button == null) return;
        var elements = button.GetComponents<LayoutElement>();
        if (elements == null || elements.Length == 0)
            elements = new[] { button.gameObject.AddComponent<LayoutElement>() };

        foreach (var element in elements)
        {
            if (element == null) continue;
            element.minWidth = width;
            element.preferredWidth = width;
            element.flexibleWidth = 0f;
            element.minHeight = height;
            element.preferredHeight = height;
            element.flexibleHeight = 0f;
        }
    }

    void BuildTabsHierarchy(bool applyDefaultLayout)
    {
        var scroll = panel.transform.Find("Scroll View") as RectTransform;
        if (scroll == null)
            scroll = panel.transform.Find(ContentBoxName + "/" + StationsPanelName + "/Scroll View") as RectTransform;

        Transform contentBox = panel.transform.Find(ContentBoxName);
        if (contentBox == null)
        {
            var boxGo = new GameObject(ContentBoxName, typeof(RectTransform), typeof(Image));
            contentBox = boxGo.transform;
            contentBox.SetParent(panel.transform, false);

            var boxImg = boxGo.GetComponent<Image>();
            boxImg.color = HudTabColors.Strip;
            boxImg.raycastTarget = true;
            applyDefaultLayout = true;
        }

        if (applyDefaultLayout)
        {
            var boxRt = (RectTransform)contentBox;
            boxRt.anchorMin = new Vector2(1f, 0f);
            boxRt.anchorMax = new Vector2(1f, 1f);
            boxRt.pivot = new Vector2(0.5f, 0.5f);
            boxRt.anchoredPosition = new Vector2(-300f, 0f);
            boxRt.sizeDelta = new Vector2(600f, 0f);

            var boxImg = contentBox.GetComponent<Image>();
            if (boxImg != null)
                boxImg.color = HudTabColors.Strip;
        }

        Transform stationsPanel = contentBox.Find(StationsPanelName);
        if (stationsPanel == null)
        {
            var stationsGo = new GameObject(StationsPanelName, typeof(RectTransform));
            stationsPanel = stationsGo.transform;
            stationsPanel.SetParent(contentBox, false);
            StretchFull((RectTransform)stationsPanel);
            ((RectTransform)stationsPanel).offsetMax = new Vector2(0f, -86f);
            ((RectTransform)stationsPanel).offsetMin = new Vector2(0f, 52f);
        }

        if (scroll != null && scroll.parent != stationsPanel)
        {
            scroll.SetParent(stationsPanel, false);
            StretchFull(scroll);
            scroll.offsetMin = Vector2.zero;
            scroll.offsetMax = Vector2.zero;
        }

        Transform floorPanel = contentBox.Find(FloorPanelName);
        if (floorPanel == null)
        {
            var floorGo = new GameObject(FloorPanelName, typeof(RectTransform), typeof(Image));
            floorPanel = floorGo.transform;
            floorPanel.SetParent(contentBox, false);
            StretchFull((RectTransform)floorPanel);
            ((RectTransform)floorPanel).offsetMax = new Vector2(0f, -86f);
            ((RectTransform)floorPanel).offsetMin = new Vector2(20f, 72f);

            var floorImg = floorGo.GetComponent<Image>();
            floorImg.color = new Color(0f, 0f, 0f, 0f);
            floorImg.raycastTarget = false;

            var listGo = new GameObject("FloorContent", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            listGo.transform.SetParent(floorPanel, false);
            var listRt = (RectTransform)listGo.transform;
            listRt.anchorMin = new Vector2(0f, 1f);
            listRt.anchorMax = new Vector2(1f, 1f);
            listRt.pivot = new Vector2(0.5f, 1f);
            listRt.anchoredPosition = Vector2.zero;
            listRt.sizeDelta = new Vector2(-40f, 0f);

            var vlg = listGo.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(16, 16, 16, 16);
            vlg.spacing = 12f;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var fitter = listGo.GetComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            floorContentParent = listGo.transform;
        }
        else
        {
            floorContentParent = floorPanel.Find("FloorContent") ?? floorPanel;
        }

        Transform customizePanel = contentBox.Find(CustomizePanelName);
        if (customizePanel == null)
        {
            var customizeGo = new GameObject(CustomizePanelName, typeof(RectTransform), typeof(Image));
            customizePanel = customizeGo.transform;
            customizePanel.SetParent(contentBox, false);
            StretchFull((RectTransform)customizePanel);
            ((RectTransform)customizePanel).offsetMax = new Vector2(0f, -86f);
            ((RectTransform)customizePanel).offsetMin = new Vector2(16f, 60f);
            var customizeImage = customizeGo.GetComponent<Image>();
            customizeImage.color = Color.clear;
            customizeImage.raycastTarget = false;
        }
        if (customizePanel.GetComponent<StoreAppearanceUI>() == null)
            customizePanel.gameObject.AddComponent<StoreAppearanceUI>();

        Transform tabBar = contentBox.Find(TabBarName);
        if (tabBar == null)
        {
            var tabGo = new GameObject(TabBarName, typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup));
            tabBar = tabGo.transform;
            tabBar.SetParent(contentBox, false);
            tabBar.SetAsFirstSibling();

            var tabRt = (RectTransform)tabBar;
            tabRt.anchorMin = new Vector2(0f, 1f);
            tabRt.anchorMax = new Vector2(1f, 1f);
            tabRt.pivot = new Vector2(0.5f, 1f);
            tabRt.anchoredPosition = new Vector2(0f, -12f);
            tabRt.sizeDelta = new Vector2(-40f, 70f);

            var tabBg = tabGo.GetComponent<Image>();
            tabBg.color = HudTabColors.Strip;
            tabBg.raycastTarget = true;

            var hlg = tabGo.GetComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(10, 10, 4, 4);
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;
        }

        EnsureTabButton(tabBar, "Tab_Stations", "Stations");
        EnsureTabButton(tabBar, "Tab_Floor", "Floor");
        EnsureTabButton(tabBar, "Tab_Customize", "Customize");

        tabButtons = new[]
        {
            tabBar.Find("Tab_Stations").GetComponent<Button>(),
            tabBar.Find("Tab_Floor").GetComponent<Button>(),
            tabBar.Find("Tab_Customize").GetComponent<Button>()
        };
        tabPanels = new[] { stationsPanel.gameObject, floorPanel.gameObject, customizePanel.gameObject };
    }

    void RemoveLegacyCustomerManagement()
    {
        if (panel != null)
        {
            Transform contentBox = panel.transform.Find(ContentBoxName);
            Transform oldTab = contentBox != null ? contentBox.Find(TabBarName + "/Tab_CustomerManagement") : null;
            Transform oldPanel = contentBox != null ? contentBox.Find("CustomerManagementPanel") : null;
            DisableAndDestroy(oldTab);
            DisableAndDestroy(oldPanel);
        }

        CustomerWaitAreaManager oldManager = CustomerWaitAreaManager.Instance != null
            ? CustomerWaitAreaManager.Instance
            : FindFirstObjectByType<CustomerWaitAreaManager>();
        if (oldManager != null)
        {
            oldManager.SetEditing(false);
            oldManager.ClearAreas();
            DestroyObject(oldManager.gameObject);
        }
    }

    static void DisableAndDestroy(Transform target)
    {
        if (target == null) return;
        target.gameObject.SetActive(false);
        DestroyObject(target.gameObject);
    }

    void WireTabButtons()
    {
        if (tabButtons == null) return;
        for (int i = 0; i < tabButtons.Length; i++)
        {
            if (tabButtons[i] == null) continue;
            int index = i;
            tabButtons[i].onClick.RemoveAllListeners();
            tabButtons[i].onClick.AddListener(() =>
            {
                if (Application.isPlaying)
                    Sfx.Play(SfxId.UiClick);
                SelectTab(index);
            });
        }
    }

    static Button EnsureTabButton(Transform tabBar, string objectName, string label)
    {
        var existing = tabBar.Find(objectName);
        GameObject go;
        if (existing != null)
            go = existing.gameObject;
        else
        {
            go = new GameObject(objectName, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(tabBar, false);

            var le = go.GetComponent<LayoutElement>();
            le.minHeight = 44f;
            le.preferredHeight = 52f;
            le.flexibleWidth = 1f;

            var img = go.GetComponent<Image>();
            img.color = HudTabColors.Idle;

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.None;

            var textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(go.transform, false);
            StretchFull((RectTransform)textGo.transform);
            var tmp = textGo.AddComponent<TextMeshProUGUI>();
            tmp.text = label;
            tmp.fontSize = 18;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.raycastTarget = false;
            if (TMP_Settings.defaultFontAsset != null)
                tmp.font = TMP_Settings.defaultFontAsset;
        }

        return go.GetComponent<Button>();
    }

    static void StretchFull(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta = Vector2.zero;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    void EnsureExpandUi()
    {
        BindOrBuildTabs(forceDefaultLayout: false);
        if (panel == null) return;
        Transform contentBox = panel.transform.Find(ContentBoxName);
        if (contentBox != null)
        {
            Transform[] descendants = contentBox.GetComponentsInChildren<Transform>(true);
            foreach (Transform child in descendants)
                if (child != null && (child.name == "ExpandFloorRow" || child.name == "ExpandFloorBar"))
                    DestroyObject(child.gameObject);
        }

        EnsureWorldExpansionPreview();
        expandUiBuilt = true;
        expansionStateKnown = false;
        RefreshExpandButton();
    }

    void EnsureWorldExpansionPreview()
    {
        if (expansionPreviewObject == null)
        {
            expansionPreviewObject = new GameObject("FloorExpansionWorldPreview",
                typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider));
            int ignoreRaycastLayer = LayerMask.NameToLayer("Ignore Raycast");
            if (ignoreRaycastLayer >= 0)
                expansionPreviewObject.layer = ignoreRaycastLayer;
            expansionPreviewMesh = new Mesh { name = "Floor Expansion Preview Mesh" };
            expansionPreviewObject.GetComponent<MeshFilter>().sharedMesh = expansionPreviewMesh;
            expansionPreviewCollider = expansionPreviewObject.GetComponent<MeshCollider>();
            expansionPreviewRenderer = expansionPreviewObject.GetComponent<MeshRenderer>();
            expansionPreviewRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            expansionPreviewRenderer.receiveShadows = false;
            Shader previewShader = Shader.Find("Sprites/Default");
            if (previewShader == null) previewShader = Shader.Find("Unlit/Color");
            if (previewShader != null)
            {
                expansionPreviewMaterial = new Material(previewShader);
                expansionPreviewMaterial.renderQueue = 3000;
                expansionPreviewRenderer.sharedMaterial = expansionPreviewMaterial;
            }
            else
                expansionPreviewRenderer.enabled = false;
        }

        if (expansionPreviewCanvas == null)
        {
            GameObject canvasObject = new GameObject("FloorExpansionConfirmationCanvas",
                typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            expansionPreviewCanvas = canvasObject.GetComponent<Canvas>();
            expansionPreviewCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            expansionPreviewCanvas.sortingOrder = 3000;
        }

        Transform canvasRoot = expansionPreviewCanvas.transform;
        if (expansionPreviewCanvas.GetComponent<GraphicRaycaster>() == null)
            expansionPreviewCanvas.gameObject.AddComponent<GraphicRaycaster>();

        EnsureExpansionPreviewWorldLabel(ref expansionPreviewWestCanvas,
            ref expansionPreviewWestLabel, "FloorExpansionWestText", new Vector2(420f, 90f), 26f);
        if (expansionPreviewWestLabel != null)
            expansionPreviewWestLabel.rectTransform.localScale = new Vector3(-1f, 1f, 1f);
        EnsureExpansionPreviewWorldLabel(ref expansionPreviewSouthCanvas,
            ref expansionPreviewSouthLabel, "FloorExpansionSouthText", new Vector2(640f, 90f), 26f);
        if (expansionPreviewSouthLabel != null)
            expansionPreviewSouthLabel.rectTransform.localScale = new Vector3(-1f, 1f, 1f);

        if (expansionConfirmRoot == null)
            BuildExpansionConfirmation(canvasRoot);
    }

    void BuildExpansionConfirmation(Transform canvasRoot)
    {
        expansionConfirmRoot = new GameObject("ConfirmFloorExpansion",
            typeof(RectTransform), typeof(Image));
        expansionConfirmRoot.transform.SetParent(canvasRoot, false);
        StretchFull((RectTransform)expansionConfirmRoot.transform);
        Image dim = expansionConfirmRoot.GetComponent<Image>();
        dim.color = new Color(0f, 0f, 0f, 0.72f);
        dim.raycastTarget = true;

        GameObject card = new GameObject("ConfirmationCard",
            typeof(RectTransform), typeof(Image));
        card.transform.SetParent(expansionConfirmRoot.transform, false);
        RectTransform cardRect = (RectTransform)card.transform;
        cardRect.anchorMin = cardRect.anchorMax = new Vector2(0.5f, 0.5f);
        cardRect.pivot = new Vector2(0.5f, 0.5f);
        cardRect.anchoredPosition = Vector2.zero;
        cardRect.sizeDelta = new Vector2(560f, 300f);
        card.GetComponent<Image>().color = new Color(0.15f, 0.18f, 0.22f, 1f);

        TextMeshProUGUI title = CreateExpansionPopupText(card.transform, "Title",
            "Confirm Floor Expansion", 27f, FontStyles.Bold);
        title.rectTransform.anchorMin = new Vector2(0f, 1f);
        title.rectTransform.anchorMax = new Vector2(1f, 1f);
        title.rectTransform.pivot = new Vector2(0.5f, 1f);
        title.rectTransform.anchoredPosition = new Vector2(0f, -24f);
        title.rectTransform.sizeDelta = new Vector2(-32f, 44f);

        expansionConfirmDetails = CreateExpansionPopupText(card.transform, "Details",
            string.Empty, 21f, FontStyles.Normal);
        expansionConfirmDetails.rectTransform.anchorMin = new Vector2(0f, 0.5f);
        expansionConfirmDetails.rectTransform.anchorMax = new Vector2(1f, 0.5f);
        expansionConfirmDetails.rectTransform.pivot = new Vector2(0.5f, 0.5f);
        expansionConfirmDetails.rectTransform.anchoredPosition = new Vector2(0f, 10f);
        expansionConfirmDetails.rectTransform.sizeDelta = new Vector2(-36f, 112f);

        Button cancelButton = CreateExpansionPopupButton(card.transform, "Cancel", false);
        RectTransform cancelRect = (RectTransform)cancelButton.transform;
        cancelRect.anchorMin = new Vector2(0.08f, 0f);
        cancelRect.anchorMax = new Vector2(0.48f, 0f);
        cancelRect.pivot = new Vector2(0.5f, 0f);
        cancelRect.anchoredPosition = new Vector2(0f, 22f);
        cancelRect.sizeDelta = new Vector2(0f, 56f);
        cancelButton.onClick.AddListener(CancelFloorExpansion);

        expansionConfirmButton = CreateExpansionPopupButton(card.transform, "Expand Floor", true);
        RectTransform confirmRect = (RectTransform)expansionConfirmButton.transform;
        confirmRect.anchorMin = new Vector2(0.52f, 0f);
        confirmRect.anchorMax = new Vector2(0.92f, 0f);
        confirmRect.pivot = new Vector2(0.5f, 0f);
        confirmRect.anchoredPosition = new Vector2(0f, 22f);
        confirmRect.sizeDelta = new Vector2(0f, 56f);
        expansionConfirmButton.onClick.AddListener(ConfirmFloorExpansion);
        expansionConfirmRoot.SetActive(false);
    }

    TextMeshProUGUI CreateExpansionPopupText(Transform parent, string name, string value,
        float size, FontStyles style)
    {
        GameObject textObject = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        textObject.transform.SetParent(parent, false);
        TextMeshProUGUI text = textObject.GetComponent<TextMeshProUGUI>();
        text.text = value;
        text.fontSize = size;
        text.fontStyle = style;
        text.alignment = TextAlignmentOptions.Center;
        text.color = Color.white;
        text.raycastTarget = false;
        text.textWrappingMode = TextWrappingModes.Normal;
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;
        return text;
    }

    Button CreateExpansionPopupButton(Transform parent, string label, bool primary)
    {
        GameObject buttonObject = new GameObject(label.Replace(" ", "") + "Button",
            typeof(RectTransform), typeof(Image), typeof(Button));
        buttonObject.transform.SetParent(parent, false);
        Image image = buttonObject.GetComponent<Image>();
        image.color = primary ? new Color(0.30f, 0.63f, 0.48f, 1f)
            : new Color(0.34f, 0.38f, 0.43f, 1f);
        Button button = buttonObject.GetComponent<Button>();
        button.targetGraphic = image;
        GameObject labelObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        labelObject.transform.SetParent(buttonObject.transform, false);
        StretchFull((RectTransform)labelObject.transform);
        TextMeshProUGUI text = labelObject.GetComponent<TextMeshProUGUI>();
        text.text = label;
        text.fontSize = 19f;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.Center;
        text.color = Color.white;
        text.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;
        return button;
    }

    void EnsureUndoFooter()
    {
        if (panel == null) return;
        foreach (PurchaseUndoFooter footer in panel.GetComponentsInChildren<PurchaseUndoFooter>(true))
            if (footer != null)
                DestroyObject(footer.gameObject);

    }

    void RefreshExpandButton()
    {
        if (!expandUiBuilt) return;
        if (grid == null) grid = GridManager.Instance != null ? GridManager.Instance : FindObjectOfType<GridManager>();
        if (money == null) money = FindObjectOfType<MoneyManager>();

        bool canSize = grid != null && grid.CanExpand(expandWidth, expandHeight);
        int currentExpandCost = GetCurrentFloorExpansionCost();
        bool canPay = money != null && money.CanAfford(currentExpandCost);
        bool planPhase = GameTimeManager.Instance == null || !GameTimeManager.Instance.IsShiftInProgress;
        bool tutorialAllowsExpansion = !OnboardingTutorial.BlocksProgression;
        bool confirming = expansionConfirmRoot != null && expansionConfirmRoot.activeSelf;
        bool buildPanelOpen = panel != null && panel.activeSelf;
        if (confirming && (!buildPanelOpen || !planPhase || !canSize || !tutorialAllowsExpansion))
        {
            expansionConfirmRoot.SetActive(false);
            confirming = false;
        }
        bool showPreview = buildPanelOpen && planPhase && canSize && !confirming && tutorialAllowsExpansion;
        bool showOverlayCanvas = buildPanelOpen && planPhase && tutorialAllowsExpansion && (canSize || confirming);
        if (expansionPreviewObject != null && expansionPreviewObject.activeSelf != showPreview)
            expansionPreviewObject.SetActive(showPreview);
        SetPreviewLabelVisible(expansionPreviewWestCanvas, showPreview && expandWidth > 0);
        SetPreviewLabelVisible(expansionPreviewSouthCanvas, showPreview && expandHeight > 0);
        if (expansionPreviewCanvas != null && expansionPreviewCanvas.gameObject.activeSelf != showOverlayCanvas)
            expansionPreviewCanvas.gameObject.SetActive(showOverlayCanvas);
        if (!showPreview || grid == null) return;

        bool geometryChanged = !expansionStateKnown || displayedFloorWidth != grid.Width
            || displayedFloorHeight != grid.Height || displayedExpandWidth != expandWidth
            || displayedExpandHeight != expandHeight || displayedGridAvailable != (grid != null)
            || displayedCanExpand != canSize || previewOrigin != grid.Origin
            || !Mathf.Approximately(previewCellSize, grid.cellSize);
        if (geometryChanged) RebuildWorldExpansionMesh();

        if (expansionPreviewMaterial != null)
            expansionPreviewMaterial.color = canPay
                ? new Color(0.20f, 0.85f, 0.54f, 0.42f)
                : new Color(1f, 0.67f, 0.18f, 0.46f);

        if (expansionPreviewWestLabel != null)
            expansionPreviewWestLabel.text = $"BUY FLOOR EXPANSION\n${currentExpandCost}";
        if (expansionPreviewSouthLabel != null)
            expansionPreviewSouthLabel.text = $"BUY FLOOR EXPANSION\n${currentExpandCost}";
        PositionExpansionPreviewLabels();

        if (confirming)
            return;

        if (Input.GetMouseButtonDown(0) && !UIInputFocusGuard.IsTyping && !PauseMenuUI.IsOpen
            && !IsPointerOverBuildOrBusinessPanel(Input.mousePosition)
            && expansionPreviewObject != null
            && expansionPreviewObject.activeInHierarchy)
        {
            BuildPlacer placer = FindFirstObjectByType<BuildPlacer>();
            bool placingOrDraggingItem = placer != null && (placer.IsPlacing || placer.IsDragging);
            Camera cam = Camera.main;
            if (!placingOrDraggingItem && cam != null && IsPointerOnExpansionPreview(cam))
                ShowExpansionConfirmation();
        }
    }

    bool IsPointerOnExpansionPreview(Camera cam)
    {
        if (grid == null || cam == null || grid.cellSize <= 0f) return false;
        int addW = Mathf.Max(0, expandWidth);
        int addH = Mathf.Max(0, expandHeight);
        int targetW = grid.Width + addW;
        int targetH = grid.Height + addH;
        float tile = grid.cellSize;
        float futureOriginX = grid.Origin.x - addW * tile;
        float futureOriginZ = grid.Origin.z - addH * tile;
        float planeY = grid.Origin.y + 0.04f;
        Ray ray = cam.ScreenPointToRay(Input.mousePosition);
        Plane previewPlane = new Plane(Vector3.up, new Vector3(0f, planeY, 0f));
        if (!previewPlane.Raycast(ray, out float distance) || distance < 0f) return false;
        if (CameraWallCutaway.IsRayBlockedByVisibleWall(ray, distance)) return false;

        Vector3 point = ray.GetPoint(distance);
        float cellX = (point.x - futureOriginX) / tile;
        float cellZ = (point.z - futureOriginZ) / tile;
        int x = Mathf.FloorToInt(cellX);
        int z = Mathf.FloorToInt(cellZ);
        if (x < 0 || z < 0 || x >= targetW || z >= targetH) return false;
        if (x >= addW && z >= addH) return false;

        float inset = 0.035f;
        float inCellX = cellX - x;
        float inCellZ = cellZ - z;
        return inCellX >= inset && inCellX <= 1f - inset
            && inCellZ >= inset && inCellZ <= 1f - inset;
    }

    bool IsPointerOverBuildOrBusinessPanel(Vector2 screenPosition)
    {
        if (IsPointerOverPanel(panel, screenPosition))
            return true;

        if (cachedManagementScreen != null && cachedManagementScreen.IsOpen
            && IsPointerOverPanel(cachedManagementScreen.managementPanel, screenPosition))
            return true;

        return false;
    }

    static bool IsPointerOverPanel(GameObject target, Vector2 screenPosition)
    {
        if (target == null || !target.activeInHierarchy)
            return false;

        RectTransform rect = target.transform as RectTransform;
        if (rect == null)
            return false;

        Canvas canvas = target.GetComponentInParent<Canvas>();
        if (canvas != null)
            canvas = canvas.rootCanvas;
        Camera eventCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.worldCamera
            : null;

        return RectTransformUtility.RectangleContainsScreenPoint(rect, screenPosition, eventCamera);
    }

    void ShowExpansionConfirmation()
    {
        if (grid == null || expansionConfirmRoot == null) return;
        int targetWidth = grid.Width + Mathf.Max(0, expandWidth);
        int targetHeight = grid.Height + Mathf.Max(0, expandHeight);
        int currentExpandCost = GetCurrentFloorExpansionCost();
        bool canPay = money != null && money.CanAfford(currentExpandCost);
        expansionConfirmDetails.text =
            $"Floor size:  {grid.Width} x {grid.Height}  →  {targetWidth} x {targetHeight}\n\nExpansion price:  ${currentExpandCost}" +
            (canPay ? string.Empty : "\n\nYou do not have enough money yet.");
        expansionConfirmButton.interactable = canPay;
        expansionConfirmRoot.SetActive(true);
        expansionConfirmRoot.transform.SetAsLastSibling();
        Sfx.Play(SfxId.UiOpen);
    }

    void CancelFloorExpansion()
    {
        if (expansionConfirmRoot != null) expansionConfirmRoot.SetActive(false);
        Sfx.Play(SfxId.UiClose);
    }

    void ConfirmFloorExpansion()
    {
        if (expansionConfirmRoot != null) expansionConfirmRoot.SetActive(false);
        OnExpandClicked();
    }

    int GetCurrentFloorExpansionCost()
    {
        int completedExpansions = 0;
        if (grid != null && grid.HasBaseline)
        {
            int widthAdded = Mathf.Max(0, grid.Width - grid.BaselineWidth);
            int heightAdded = Mathf.Max(0, grid.Height - grid.BaselineHeight);
            int widthExpansionCount = expandWidth > 0 ? widthAdded / expandWidth : 0;
            int heightExpansionCount = expandHeight > 0 ? heightAdded / expandHeight : 0;

            if (expandWidth > 0 && expandHeight > 0)
                completedExpansions = Mathf.Min(widthExpansionCount, heightExpansionCount);
            else
                completedExpansions = Mathf.Max(widthExpansionCount, heightExpansionCount);
        }

        return InitialFloorExpansionCost + completedExpansions * FloorExpansionCostIncrease;
    }

    void RebuildWorldExpansionMesh()
    {
        if (grid == null || expansionPreviewMesh == null) return;
        int addW = Mathf.Max(0, expandWidth);
        int addH = Mathf.Max(0, expandHeight);
        int targetW = grid.Width + addW;
        int targetH = grid.Height + addH;
        float tile = Mathf.Max(0.01f, grid.cellSize);
        float y = grid.Origin.y + 0.04f;
        float futureOriginX = grid.Origin.x - addW * tile;
        float futureOriginZ = grid.Origin.z - addH * tile;
        var vertices = new List<Vector3>();
        var triangles = new List<int>();

        float existingMinX = grid.Origin.x;
        float existingMinZ = grid.Origin.z;
        float expandedMaxX = futureOriginX + targetW * tile;
        float expandedMaxZ = futureOriginZ + targetH * tile;
        if (addW > 0)
            AddExpansionPreviewQuad(vertices, triangles, futureOriginX, existingMinX,
                futureOriginZ, expandedMaxZ, y);
        if (addH > 0)
            AddExpansionPreviewQuad(vertices, triangles, existingMinX, expandedMaxX,
                futureOriginZ, existingMinZ, y);

        expansionPreviewMesh.Clear();
        expansionPreviewMesh.SetVertices(vertices);
        expansionPreviewMesh.SetTriangles(triangles, 0);
        expansionPreviewMesh.RecalculateBounds();
        expansionPreviewCollider.sharedMesh = null;
        expansionPreviewCollider.sharedMesh = expansionPreviewMesh;
        displayedFloorWidth = grid.Width;
        displayedFloorHeight = grid.Height;
        displayedExpandWidth = expandWidth;
        displayedExpandHeight = expandHeight;
        previewOrigin = grid.Origin;
        previewCellSize = grid.cellSize;
        displayedGridAvailable = true;
        displayedCanExpand = grid.CanExpand(expandWidth, expandHeight);
        expansionStateKnown = true;
    }

    static void AddExpansionPreviewQuad(List<Vector3> vertices, List<int> triangles,
        float minX, float maxX, float minZ, float maxZ, float y)
    {
        int i = vertices.Count;
        vertices.Add(new Vector3(minX, y, minZ));
        vertices.Add(new Vector3(minX, y, maxZ));
        vertices.Add(new Vector3(maxX, y, maxZ));
        vertices.Add(new Vector3(maxX, y, minZ));
        triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
        triangles.Add(i); triangles.Add(i + 2); triangles.Add(i + 3);
    }

    void EnsureExpansionPreviewWorldLabel(ref Canvas canvas, ref TextMeshProUGUI label,
        string objectName, Vector2 canvasSize, float fontSize)
    {
        if (canvas != null && label != null) return;

        GameObject labelCanvasObject = new GameObject(objectName,
            typeof(RectTransform), typeof(Canvas));
        canvas = labelCanvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 30;
        RectTransform worldCanvasRect = (RectTransform)labelCanvasObject.transform;
        worldCanvasRect.sizeDelta = canvasSize;
        worldCanvasRect.localScale = Vector3.one * 0.01f;

        GameObject textObject = new GameObject("Label",
            typeof(RectTransform), typeof(TextMeshProUGUI));
        textObject.transform.SetParent(labelCanvasObject.transform, false);
        RectTransform labelRect = (RectTransform)textObject.transform;
        StretchFull(labelRect);
        label = textObject.GetComponent<TextMeshProUGUI>();
        label.fontSize = fontSize;
        label.alignment = TextAlignmentOptions.Center;
        label.color = Color.white;
        label.fontStyle = FontStyles.Bold;
        label.raycastTarget = false;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.margin = new Vector4(4f, 2f, 4f, 2f);
        label.outlineColor = new Color32(8, 12, 18, 240);
        label.outlineWidth = 0.2f;
        if (TMP_Settings.defaultFontAsset != null)
            label.font = TMP_Settings.defaultFontAsset;
    }

    static void SetPreviewLabelVisible(Canvas labelCanvas, bool visible)
    {
        if (labelCanvas != null && labelCanvas.gameObject.activeSelf != visible)
            labelCanvas.gameObject.SetActive(visible);
    }

    void PositionExpansionPreviewLabels()
    {
        if (grid == null) return;

        int addW = Mathf.Max(0, expandWidth);
        int addH = Mathf.Max(0, expandHeight);
        float tile = grid.cellSize;
        float labelCenterY = grid.Origin.y + 0.055f;

        if (expansionPreviewWestCanvas != null && addW > 0)
        {
            // Put this label on the western preview strip, facing inward so it
            // reads from outside the store's west wall.
            Vector3 westSidePosition = new Vector3(
                grid.Origin.x - addW * tile * 0.5f,
                labelCenterY,
                grid.Origin.z + grid.Height * tile * 0.5f);
            expansionPreviewWestCanvas.transform.SetPositionAndRotation(
                westSidePosition, Quaternion.LookRotation(Vector3.up, Vector3.right));
        }

        if (expansionPreviewSouthCanvas != null && addH > 0)
        {
            Vector3 southSidePosition = new Vector3(
                grid.Origin.x + grid.Width * tile * 0.5f,
                labelCenterY,
                grid.Origin.z - addH * tile * 0.5f);
            expansionPreviewSouthCanvas.transform.SetPositionAndRotation(
                southSidePosition, Quaternion.LookRotation(Vector3.up, Vector3.forward));
        }
    }
    void OnExpandClicked()
    {
        if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress) return;
        if (grid == null) grid = GridManager.Instance != null ? GridManager.Instance : FindObjectOfType<GridManager>();
        if (money == null) money = FindObjectOfType<MoneyManager>();
        if (grid == null || money == null) return;
        int currentExpandCost = GetCurrentFloorExpansionCost();

        if (!grid.CanExpand(expandWidth, expandHeight))
        {
            RefreshExpandButton();
            return;
        }
        if (!money.TrySpend(currentExpandCost))
        {
            RefreshExpandButton();
            Sfx.Play(SfxId.UiError);
            return;
        }
        Sfx.Play(SfxId.SpendMoney);

        if (!grid.TryExpand(expandWidth, expandHeight))
        {
            money.AddMoney(currentExpandCost);
            Sfx.Play(SfxId.UiError);
        }
        else
        {
            Sfx.Play(SfxId.GridExpand);
            var undo = PurchaseUndoManager.Ensure();
            if (undo != null)
                undo.RecordFloorExpand(expandWidth, expandHeight, currentExpandCost);
            TutorialVoiceEvents.Raise(TutorialVoiceEventId.FloorExpanded);
            TutorialVoiceEvents.Raise(TutorialVoiceEventId.CapacityInvested);
        }

        RefreshExpandButton();
    }

    void OnDestroy()
    {
        if (expansionPreviewObject != null) DestroyObject(expansionPreviewObject);
        if (expansionPreviewCanvas != null) DestroyObject(expansionPreviewCanvas.gameObject);
        if (expansionPreviewWestCanvas != null) DestroyObject(expansionPreviewWestCanvas.gameObject);
        if (expansionPreviewSouthCanvas != null) DestroyObject(expansionPreviewSouthCanvas.gameObject);
        if (expansionPreviewMesh != null) DestroyObject(expansionPreviewMesh);
        if (expansionPreviewMaterial != null) DestroyObject(expansionPreviewMaterial);
    }

    static void DestroyObject(Object obj)
    {
        if (obj == null) return;
        if (Application.isPlaying)
            Destroy(obj);
        else
            DestroyImmediate(obj);
    }
}
