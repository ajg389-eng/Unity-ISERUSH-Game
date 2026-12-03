using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

public class BuildPlacer : MonoBehaviour
{
    public GameModeManager modeManager;
    public GridManager grid;
    public InventoryManager inventory;

    [Header("Raycast")]
    public LayerMask floorLayer;
    [Tooltip("Layers to raycast for drag-to-move. Leave as Nothing to use Everything. Or set to a 'Placeable' layer and put station prefabs on that layer so the floor doesn't block clicks.")]
    public LayerMask placeableLayer;

    [Header("UI")]
    public TextMeshProUGUI placementHintText; // "LMB place | ESC cancel"

    private ItemDefinition placingItem;
    private bool pendingPurchaseForPlacement;
    ItemDefinition recommendedRecipeOutput;
    ItemDefinition recommendedSupplyItem;
    GameObject recommendedFlowAnchorStation;
    bool recommendedStationFeedsAnchor;
    bool cancelAfterSingleRecommendedPlacement;
    private GameObject ghost;
    /// <summary>0, 1, 2, 3 = 0�, 90�, 180�, 270� around Y. Used while placing.</summary>
    private int placementRotation;

    private GameObject draggingObject;
    private GameObject previewVisibilityOwner;
    private Renderer[] previewVisibilityRenderers;
    private bool[] previewVisibilityOriginalStates;
    private bool previewRenderersHidden;
    sealed class PlacementPreviewTintState
    {
        public Renderer[] renderers;
        public MaterialPropertyBlock[] originalPropertyBlocks;
        public bool tintApplied;
    }
    readonly Dictionary<GameObject, PlacementPreviewTintState> placementPreviewTintStates =
        new Dictionary<GameObject, PlacementPreviewTintState>();
    private static readonly int PreviewColorId = Shader.PropertyToID("_Color");
    private static readonly int PreviewBaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int PreviewTintColorId = Shader.PropertyToID("_TintColor");
    private static readonly int PreviewTintId = Shader.PropertyToID("_Tint");
    private BuildFootprint dragFootprint;
    private StationSelectionHighlight dragSelectionHighlight;
    private int dragOrigX, dragOrigY;
    /// <summary>0, 1, 2, 3 = 0�, 90�, 180�, 270� while dragging.</summary>
    private int dragRotation;
    private int dragOrigRotation;
    private CounterMountedItem draggingMountedItem;
    private GroundPickupStationPlacement draggingGroundPickupStation;
    private CounterSurface dragOriginalSurface;
    private int dragOriginalSlot = -1;
    private CounterSurface dragOriginalGroundPickupSurface;
    private int dragOriginalGroundPickupSlot = -1;
    private Vector3 dragOriginalPosition;
    private Quaternion dragOriginalWorldRotation;
    private CustomerWallDoor draggingWallDoor;
    private CustomerWallDoor.WallSide dragOriginalWallSide;
    bool hasDoorPreviewWallLocation;
    Vector3 lastDoorPreviewWallPosition;
    CustomerWallDoor.WallSide lastDoorPreviewWallSide;
    readonly List<GameObject> selectedObjects = new List<GameObject>();
    readonly List<GroupMoveMember> groupMoveMembers = new List<GroupMoveMember>();
    readonly List<GameObject> boxSelectionCandidates = new List<GameObject>();
    readonly HashSet<GameObject> boxSelectionCandidateSet = new HashSet<GameObject>();
    bool boxSelectionPending;
    bool boxSelectionActive;
    bool boxSelectionAdditive;
    Vector2 boxSelectionStart;
    Canvas boxSelectionCanvas;
    RectTransform boxSelectionRect;
    Image boxSelectionImage;
    BuildStationActionBar actionBar;
    PostTutorialStationActionMenu postTutorialActionMenu;
    Canvas placementCostCanvas;
    RectTransform placementCostLabelRect;
    TextMeshProUGUI placementCostLabel;
    // Retained only for the legacy private drag helper. Selection no longer calls it.
    const float EditDoubleClickSeconds = 0.75f;
    float lastEditClickTime = -999f;
    int lastEditClickId;

    bool IsStationEditingLocked => GameTimeManager.Instance != null
        && GameTimeManager.Instance.IsShiftInProgress
        && !ShiftPlanningUI.IsPlanning;

    sealed class GroupMoveMember
    {
        public GameObject root;
        public BuildFootprint footprint;
        public int originalX;
        public int originalY;
        public int offsetX;
        public int offsetY;
        public int sizeX;
        public int sizeY;
        public Vector3 originalPosition;
        public Quaternion originalRotation;
    }

    public bool IsPlacing => placingItem != null;
    public ItemDefinition CurrentPlacementItem => placingItem;
    public bool IsDragging => draggingObject != null || groupMoveMembers.Count > 0;

    internal void CollectMovingObjects(List<GameObject> results)
    {
        results.Clear();
        if (draggingObject != null) results.Add(draggingObject);
        foreach (GroupMoveMember member in groupMoveMembers)
            if (member.root != null) results.Add(member.root);
    }

    internal bool TryGetMovePreviewFootprint(GameObject target, out RectInt footprint)
    {
        footprint = default;
        // Mounted items use the counter's existing footprint; wall fixtures do
        // not occupy kitchen tiles.
        if (target == draggingObject && (draggingMountedItem != null || draggingWallDoor != null))
            return false;

        BuildFootprint buildFootprint = target == draggingObject
            ? dragFootprint : target.GetComponent<BuildFootprint>();
        if (buildFootprint == null) return false;
        GetFootprintAtCurrentPose(target, buildFootprint, out int x, out int y,
            out int sizeX, out int sizeY, out _);
        if (x < 0 || y < 0) return false;
        footprint = new RectInt(x, y, sizeX, sizeY);
        return true;
    }

    public IReadOnlyList<GameObject> SelectedObjects => selectedObjects;
    public int SelectedStationCount
    {
        get
        {
            CleanupSelection();
            return selectedObjects.Count;
        }
    }
    public bool HasFixedDoorSelected
    {
        get
        {
            CleanupSelection();
            for (int i = 0; i < selectedObjects.Count; i++)
                if (selectedObjects[i].GetComponent<CustomerWallDoor>() != null)
                    return true;
            return false;
        }
    }
    public bool IsCounterPlacementActive =>
        (placingItem != null && placingItem.placementSurface == ItemDefinition.PlacementSurface.Counter)
        || draggingMountedItem != null;
    public bool IsCustomerWallPlacementActive =>
        (placingItem != null && placingItem.placementSurface == ItemDefinition.PlacementSurface.CustomerWall)
        || draggingWallDoor != null;
    public int CounterHoverSpan => placingItem != null
        && placingItem.placementSurface == ItemDefinition.PlacementSurface.Counter
            ? Mathf.Max(1, placingItem.counterSlotSpan)
            : draggingMountedItem != null && draggingMountedItem.itemDefinition != null
                ? Mathf.Max(1, draggingMountedItem.itemDefinition.counterSlotSpan)
                : 1;

    void Start()
    {
        GameObject staticCounter = GameObject.Find("Countertop");
        if (staticCounter != null)
        {
            CounterSurface surface = staticCounter.GetComponent<CounterSurface>();
            if (surface == null) surface = staticCounter.AddComponent<CounterSurface>();
            surface.slotCount = 10;
            surface.InitializeGroundStationPlacement();
            surface.EnsurePlacementCollider();
            if (staticCounter.GetComponent<GridObstacle>() == null)
                staticCounter.AddComponent<GridObstacle>();
            if (grid != null) grid.ResyncOccupancyFromScene();
        }
        EnsureRequiredCustomerDoors();
        SetHint(false);
        actionBar = BuildStationActionBar.EnsureFor(this);
        postTutorialActionMenu = PostTutorialStationActionMenu.EnsureFor(this);
    }

    void Update()
    {
        // The action bar is independent of placement/input processing. Keep it
        // available even while another component claims this frame's pointer or
        // scene references are still resolving during the tutorial handoff.
        if (actionBar == null || !actionBar.isActiveAndEnabled)
            actionBar = BuildStationActionBar.EnsureFor(this);
        if (postTutorialActionMenu == null || !postTutorialActionMenu.isActiveAndEnabled)
            postTutorialActionMenu = PostTutorialStationActionMenu.EnsureFor(this);

        if (WallPhotoDrag.InputClaimed) return;
        if (!modeManager || !grid || !inventory) return;

        // Flow editing captures world clicks for station-to-station links.
        // Do not let the unified Kitchen workspace's build input start or
        // continue a placement/move gesture at the same time.
        if (ManagementModeController.Instance != null
            && ManagementModeController.Instance.IsCapturingFlow)
            return;

        // The Kitchen Stations tab combines Build mode placement with Manage
        // mode station inspection. The management controller owns ordinary
        // station selection there; this controller owns placement and moving.
        bool unifiedStationWorkspace = MainHudTabs.IsKitchenWorkspaceOpen;
        if (modeManager.CurrentMode != GameModeManager.Mode.Build && !unifiedStationWorkspace)
        {
            CancelBoxSelection();
            CancelPlacement();
            CancelDrag();
            ClearStationSelection();
            return;
        }

        if (IsStationEditingLocked)
        {
            CancelBoxSelection();
            CancelPlacement();
            CancelDrag();
            actionBar?.Refresh();
            if (!UIInputFocusGuard.IsPointerOverBlockingPanel
                && !(actionBar != null && actionBar.IsPointerOver)
                && !(postTutorialActionMenu != null && postTutorialActionMenu.IsPointerOver)
                && Input.GetMouseButtonDown(0) && !unifiedStationWorkspace)
                TrySelectStation();
            return;
        }

        // A placement may be waiting to purchase its station on a valid tile.
        // Cancel only if neither owned stock nor a pending placement purchase exists.
        if (IsPlacing && inventory.GetCount(placingItem) <= 0 && !pendingPurchaseForPlacement)
        {
            CancelPlacement();
            return;
        }

        // Cancel (placement or drag). Only consume Escape when there is something to cancel
        // so the pause menu can still open in Build mode.
        if (!UIInputFocusGuard.IsTyping && Input.GetKeyDown(KeyCode.Escape)
            && (IsDragging || IsPlacing || boxSelectionPending || boxSelectionActive))
        {
            if (PauseMenuUI.IsOpen)
                return;

            if (boxSelectionPending || boxSelectionActive)
                CancelBoxSelection();
            else if (IsDragging)
                CancelDrag();
            else
                CancelPlacement();
            // Cancellation keeps any previously owned stock and never charges
            // a pending station purchase. Refresh the visible placement prices.
            var inventoryUI = FindFirstObjectByType<InventoryUI>(FindObjectsInactive.Include);
            if (inventoryUI != null) inventoryUI.RefreshAll();
            PauseMenuUI.MarkEscapeHandled();
            return;
        }

        // Block only the visible Inventory / Management rectangles. Transparent
        // full-screen canvas roots must not prevent interaction with the world.
        // Allow placement on tiles beneath the hidden HUD.
        if (!IsDragging && !boxSelectionPending && !boxSelectionActive
            && (UIInputFocusGuard.IsPointerOverBlockingPanel
            || (actionBar != null && actionBar.IsPointerOver)
            || (postTutorialActionMenu != null && postTutorialActionMenu.IsPointerOver))) return;

        // Clicking an already placed station while an inventory ghost is active
        // means the player is targeting that station for repositioning.
        if (IsPlacing && Input.GetMouseButtonDown(0) && GetStationUnderPointer() != null)
        {
            CancelPlacement();
            TrySelectStation();
            return;
        }

        // ---- Dragging a placed object ----
        if (IsDragging)
        {
            if (PauseMenuUI.IsOpen || Input.GetMouseButton(1)) return;

            if (groupMoveMembers.Count > 0)
            {
                UpdateGroupMove();
                return;
            }

            if (draggingWallDoor != null)
            {
                if (TryGetCustomerWallPlacement(draggingObject, out Vector3 doorPosition,
                    out Quaternion doorRotation, out CustomerWallDoor.WallSide doorSide))
                {
                    draggingObject.transform.SetPositionAndRotation(doorPosition, doorRotation);
                    draggingWallDoor.wallSide = doorSide;
                    RequestDoorPreviewWallRefresh(doorPosition, doorSide);
                    if (Input.GetMouseButtonDown(0))
                        TryPlaceDraggedDoor(doorPosition, doorRotation, doorSide);
                }
                return;
            }

            if (draggingGroundPickupStation != null)
            {
                if (!UIInputFocusGuard.IsTyping && Input.GetKeyDown(KeyCode.R)
                    && !IsRotationLocked(draggingGroundPickupStation.GetItemDefinition(), draggingObject))
                {
                    dragRotation = (dragRotation + 1) % 4;
                    Sfx.Play(SfxId.BuildRotate);
                }

                if (TryGetGroundPickupTarget(out CounterSurface groundSurface, out int groundSlot))
                {
                    ItemDefinition item = draggingGroundPickupStation.GetItemDefinition();
                    if (item != null)
                    {
                        draggingObject.transform.rotation = Quaternion.Euler(
                            item.placementEuler + Vector3.up * (dragRotation * 90f));
                        Vector3 position = groundSurface.GetSlotWorldCenter(groundSlot);
                        position.y = GetYOnFloor(draggingObject, grid != null ? grid.Origin.y : position.y);
                        draggingObject.transform.position = position;
                        if (Input.GetMouseButtonDown(0))
                            TryPlaceDraggedGroundPickupStation(groundSurface, groundSlot);
                    }
                }
                return;
            }

            if (!UIInputFocusGuard.IsTyping && Input.GetKeyDown(KeyCode.R) && !IsCurrentDragRotationLocked())
            {
                dragRotation = (dragRotation + 1) % 4;
                ApplyDraggedRotation();
                Sfx.Play(SfxId.BuildRotate);
            }

            if (draggingMountedItem != null)
            {
                if (TryGetHoveredCounter(out CounterSurface counter, out int slot, requireAvailable: true))
                {
                    PositionOnCounter(draggingObject, draggingMountedItem.itemDefinition, counter, slot, dragRotation);
                    if (Input.GetMouseButtonDown(0))
                        TryPlaceDraggedOnCounter(counter, slot);
                }
                return;
            }

            if (TryGetHoveredCell(out int dx, out int dy, out bool dragPlacementValid))
            {
                GetEffectiveDragSize(out int sx, out int sy);
                ClampPlacementOrigin(ref dx, ref dy, sx, sy);
                SetPreviewVisible(draggingObject, true);
                Vector3 pos = grid.GetFootprintCenter(dx, dy, sx, sy);
                pos.y = GetYOnFloor(draggingObject, grid.Origin.y);
                draggingObject.transform.position = pos;
                SetPlacementPreviewValidity(draggingObject, dragPlacementValid);
                if (Input.GetMouseButtonDown(0))
                {
                    if (dragPlacementValid) TryPlaceDraggedAt(dx, dy);
                    else Sfx.Play(SfxId.BuildPlaceFail);
                }
            }
            else
            {
                SetPlacementPreviewValidity(draggingObject, true);
                SetPreviewVisible(draggingObject, false);
            }
            return;
        }

        // ---- Placing new item from inventory ----
        if (!IsPlacing)
        {
            if (boxSelectionPending || boxSelectionActive)
            {
                UpdateBoxSelectionGesture();
                return;
            }

            if (Input.GetMouseButtonDown(0) && !PauseMenuUI.IsOpen
                && TryBeginBoxSelection())
                return;

            if (Input.GetMouseButtonDown(0) && !unifiedStationWorkspace)
                TrySelectStation();
            return;
        }

        if (placingItem.placementSurface == ItemDefinition.PlacementSurface.CustomerWall)
        {
            if (TryGetCustomerWallPlacement(ghost, out Vector3 doorPosition,
                out Quaternion doorRotation, out CustomerWallDoor.WallSide doorSide))
            {
                ghost.transform.SetPositionAndRotation(doorPosition, doorRotation);
                if (Input.GetMouseButtonDown(0))
                    TryPlaceCustomerDoor(doorPosition, doorRotation, doorSide);
            }
            return;
        }

        if (IsPickupStationDefinition(placingItem))
        {
            if (!UIInputFocusGuard.IsTyping && Input.GetKeyDown(KeyCode.R) && !IsRotationLocked(placingItem, ghost))
            {
                placementRotation = (placementRotation + 1) % 4;
                Sfx.Play(SfxId.BuildRotate);
            }

            if (TryGetGroundPickupTarget(out CounterSurface surface, out int slot))
            {
                if (ghost != null)
                {
                    ghost.SetActive(true);
                    ghost.transform.rotation = Quaternion.Euler(
                        placingItem.placementEuler + Vector3.up * (placementRotation * 90f));
                    Vector3 ghostPosition = surface.GetSlotWorldCenter(slot);
                    ghost.transform.position = ghostPosition;
                    ghostPosition.y = GetYOnFloor(ghost, grid.Origin.y);
                    ghost.transform.position = ghostPosition;
                }
                if (Input.GetMouseButtonDown(0))
                    TryPlaceGroundPickupStation(surface, slot);
            }
            else if (ghost != null)
                ghost.SetActive(false);
            return;
        }

        if (placingItem.placementSurface == ItemDefinition.PlacementSurface.Counter)
        {
            if (!UIInputFocusGuard.IsTyping && Input.GetKeyDown(KeyCode.R) && !IsRotationLocked(placingItem, ghost))
            {
                placementRotation = (placementRotation + 1) % 4;
                Sfx.Play(SfxId.BuildRotate);
            }

            if (TryGetHoveredCounter(out CounterSurface counter, out int slot, requireAvailable: true))
            {
                PositionOnCounter(ghost, placingItem, counter, slot, placementRotation);
                if (Input.GetMouseButtonDown(0))
                    TryPlaceOnCounter(counter, slot);
            }
            return;
        }

        // R = rotate while placing
        if (!UIInputFocusGuard.IsTyping && Input.GetKeyDown(KeyCode.R) && !IsRotationLocked(placingItem, ghost))
        {
            placementRotation = (placementRotation + 1) % 4;
            if (ghost)
                ghost.transform.rotation = Quaternion.Euler(placingItem.placementEuler + Vector3.up * (placementRotation * 90f));
            Sfx.Play(SfxId.BuildRotate);
        }

        // Move ghost to hovered cell (centered on footprint if multi-tile)
        if (TryGetHoveredCell(out int x, out int y, out bool placementValid))
        {
            GetEffectivePlacementSize(out int sizeX, out int sizeY);
            ClampPlacementOrigin(ref x, ref y, sizeX, sizeY);
            if (ghost)
            {
                SetPreviewVisible(ghost, true);
                Vector3 pos = grid.GetFootprintCenter(x, y, sizeX, sizeY);
                pos.y = GetYOnFloor(ghost, grid.Origin.y);
                ghost.transform.position = pos;
                SetPlacementPreviewValidity(ghost, placementValid);
            }
            if (Input.GetMouseButtonDown(0))
            {
                if (placementValid) TryPlaceAt(x, y);
                else Sfx.Play(SfxId.BuildPlaceFail);
            }
        }
        else
        {
            SetPlacementPreviewValidity(ghost, true);
            SetPreviewVisible(ghost, false);
        }
    }

    void LateUpdate()
    {
        RefreshPlacementCostCursor();
    }

    void OnDestroy()
    {
        if (placementCostCanvas != null)
            Destroy(placementCostCanvas.gameObject);
        if (boxSelectionCanvas != null)
            Destroy(boxSelectionCanvas.gameObject);
    }

    void RefreshPlacementCostCursor()
    {
        int cost = pendingPurchaseForPlacement && inventory != null && placingItem != null
            ? inventory.GetPurchasePrice(placingItem) : 0;
        bool show = cost > 0 && Cursor.visible;
        if (!show)
        {
            if (placementCostCanvas != null && placementCostCanvas.gameObject.activeSelf)
                placementCostCanvas.gameObject.SetActive(false);
            return;
        }

        EnsurePlacementCostCursor();
        if (placementCostCanvas == null || placementCostLabel == null || placementCostLabelRect == null)
            return;

        if (!placementCostCanvas.gameObject.activeSelf)
            placementCostCanvas.gameObject.SetActive(true);
        placementCostLabel.text = "-$" + cost;

        RectTransform canvasRect = placementCostCanvas.transform as RectTransform;
        Vector2 screenPoint = Input.mousePosition;
        screenPoint.x = Mathf.Min(screenPoint.x + 28f, Screen.width - 118f);
        screenPoint.y = Mathf.Clamp(screenPoint.y - 8f, 18f, Screen.height - 18f);
        if (canvasRect != null
            && RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect,
                screenPoint, null, out Vector2 localPoint))
            placementCostLabelRect.anchoredPosition = localPoint;
    }

    void EnsurePlacementCostCursor()
    {
        if (placementCostCanvas != null) return;

        GameObject canvasObject = new GameObject("PlacementCostCursorCanvas",
            typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        placementCostCanvas = canvasObject.GetComponent<Canvas>();
        placementCostCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        placementCostCanvas.overrideSorting = true;
        placementCostCanvas.sortingOrder = 32760;
        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        canvasObject.SetActive(false);

        GameObject labelObject = new GameObject("PlacementCost", typeof(RectTransform),
            typeof(TextMeshProUGUI), typeof(Outline));
        labelObject.transform.SetParent(canvasObject.transform, false);
        placementCostLabelRect = labelObject.GetComponent<RectTransform>();
        placementCostLabelRect.anchorMin = placementCostLabelRect.anchorMax = new Vector2(0.5f, 0.5f);
        placementCostLabelRect.pivot = new Vector2(0f, 0.5f);
        placementCostLabelRect.sizeDelta = new Vector2(112f, 28f);

        placementCostLabel = labelObject.GetComponent<TextMeshProUGUI>();
        placementCostLabel.text = string.Empty;
        placementCostLabel.fontSize = 18f;
        placementCostLabel.fontStyle = FontStyles.Bold;
        placementCostLabel.color = new Color32(255, 72, 72, 255);
        placementCostLabel.alignment = TextAlignmentOptions.MidlineLeft;
        placementCostLabel.textWrappingMode = TextWrappingModes.NoWrap;
        placementCostLabel.overflowMode = TextOverflowModes.Overflow;
        placementCostLabel.raycastTarget = false;

        Outline outline = labelObject.GetComponent<Outline>();
        outline.effectColor = new Color32(22, 25, 31, 235);
        outline.effectDistance = new Vector2(1f, -1f);
        outline.useGraphicAlpha = true;
    }

    public void BeginPlacement(ItemDefinition item)
    {
        recommendedRecipeOutput = null;
        recommendedSupplyItem = null;
        recommendedFlowAnchorStation = null;
        recommendedStationFeedsAnchor = false;
        cancelAfterSingleRecommendedPlacement = false;
        if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress) return;
        if (item == null || item.prefab == null) return;
        bool shakeStationLocked = item.IsTieredStation && item.stationFamily == "Shake Station"
            && item.stationMark == 1
            && !MilestoneFeatures.HasReached(MilestoneFeatures.RestaurantBasics);
        bool mk2StationLocked = item.IsTieredStation && item.stationMark >= 2
            && !MilestoneFeatures.Mk2StationsUnlocked;
        if (OnboardingTutorial.IsStationLocked(item) || shakeStationLocked || mk2StationLocked) return;
        if (inventory == null)
            inventory = FindFirstObjectByType<InventoryManager>();
        if (inventory == null || !inventory.CanBeginPlacement(item))
        {
            if (placingItem == item)
                CancelPlacement();
            Sfx.Play(SfxId.UiError);
            return;
        }

        placingItem = item;
        pendingPurchaseForPlacement = inventory.GetCount(item) <= 0;
        placementRotation = GetInitialPlacementRotation(item);
        hasDoorPreviewWallLocation = false;

        // Make a ghost preview
        if (ghost) Destroy(ghost);
        ghost = Instantiate(item.prefab);
        ghost.name = item.prefab.name + " Ghost";
        foreach (var previewRegister in ghost.GetComponentsInChildren<Register>(true))
        {
            previewRegister.isPlacementPreview = true;
        }
        ghost.transform.localScale = GetPlacementScale(item);
        ghost.transform.rotation = Quaternion.Euler(item.placementEuler + Vector3.up * (placementRotation * 90f));

        if (item.placementSurface == ItemDefinition.PlacementSurface.CustomerWall
            && ghost.GetComponent<CustomerWallDoor>() == null)
            ghost.AddComponent<CustomerWallDoor>();

        // Keep the original opaque materials: custom station shaders do not all support transparency.

        // Optional: disable colliders so raycasts don�t hit the ghost
        foreach (var c in ghost.GetComponentsInChildren<Collider>())
            c.enabled = false;

        SetHint(true);
        Sfx.Play(SfxId.BuildPickup);
    }

    public void BeginRecommendedPlacement(ItemDefinition item, ItemDefinition recipeOutput,
        ItemDefinition supplyItem, GameObject flowAnchorStation, bool stationFeedsAnchor)
    {
        BeginPlacement(item);
        if (!IsPlacing || placingItem != item) return;
        recommendedRecipeOutput = recipeOutput;
        recommendedSupplyItem = supplyItem;
        recommendedFlowAnchorStation = flowAnchorStation;
        recommendedStationFeedsAnchor = stationFeedsAnchor;
        cancelAfterSingleRecommendedPlacement = true;
    }

    static int GetInitialPlacementRotation(ItemDefinition item)
    {
        // Keep mounting directions for counters and doors. Floor stations start
        // reversed from the original default, ready to back onto the wall.
        if (item.placementSurface != ItemDefinition.PlacementSurface.Floor
            || IsRotationLocked(item, item.prefab)) return 0;
        // Assembly's model faces opposite the other floor stations.
        if (item.prefab != null && item.prefab.GetComponentInChildren<AssemblyStation>(true) != null)
            return 0;
        return 2;
    }
    public void CancelPlacement()
    {
        placingItem = null;
        pendingPurchaseForPlacement = false;
        recommendedRecipeOutput = null;
        recommendedSupplyItem = null;
        recommendedFlowAnchorStation = null;
        recommendedStationFeedsAnchor = false;
        cancelAfterSingleRecommendedPlacement = false;
        hasDoorPreviewWallLocation = false;

        if (ghost)
        {
            ReleasePlacementPreviewTint(ghost);
            ghost.SetActive(false);
            Destroy(ghost);
        }
        ghost = null;

        SetHint(false);
    }

    void SetHint(bool show, bool dragging = false)
    {
        string instruction = null;
        bool rotationLocked = show && (dragging
            ? IsCurrentDragRotationLocked()
            : IsRotationLocked(placingItem, ghost));
        if (dragging)
        {
            instruction = rotationLocked
                ? "LMB: Place    RMB: Camera    ESC: Cancel"
                : "LMB: Place    R: Rotate    RMB: Camera    ESC: Cancel";
        }
        else if (IsPickupStationDefinition(placingItem))
            instruction = "Click a counter slot    LMB: Place    ESC: Cancel";
        else if (placingItem != null && placingItem.placementSurface == ItemDefinition.PlacementSurface.Counter)
            instruction = rotationLocked
                ? "LMB: Place on counter    ESC: Cancel"
                : "LMB: Place on counter    R: Rotate    ESC: Cancel";
        else if (placingItem != null && placingItem.placementSurface == ItemDefinition.PlacementSurface.CustomerWall)
            instruction = "Click a lobby wall    LMB: Place    ESC: Cancel";
        else if (show)
            instruction = rotationLocked
                ? "LMB: Place    ESC: Cancel"
                : "LMB: Place    R: Rotate    ESC: Cancel";

        if (show && pendingPurchaseForPlacement && inventory != null && placingItem != null)
        {
            int placementPrice = inventory.GetPurchasePrice(placingItem);
            instruction += placementPrice > 0
                ? "    |    $" + placementPrice + " charged on placement"
                : "    |    Free on placement";
        }

        // The bottom action bar owns placement guidance when available, keeping
        // selection status, controls, and buttons in one connected component.
        if (actionBar != null)
        {
            if (placementHintText != null)
            {
                Transform legacyParent = placementHintText.transform.parent;
                GameObject legacyRoot = legacyParent != null && legacyParent.name == "KeybindTipPanel"
                    ? legacyParent.gameObject
                    : placementHintText.gameObject;
                legacyRoot.SetActive(false);
            }
            actionBar.SetPlacementInstruction(show ? instruction : null);
            postTutorialActionMenu?.SetPlacementInstruction(show ? instruction : null);
            return;
        }

        if (placementHintText == null) return;
        Transform hintParent = placementHintText.transform.parent;
        GameObject hintRoot = hintParent != null && hintParent.name == "KeybindTipPanel"
            ? hintParent.gameObject
            : placementHintText.gameObject;

        StyleAndPositionPlacementHint(hintRoot);
        hintRoot.SetActive(show);
        if (show) placementHintText.text = instruction;
        InputPromptLibrary.ApplyToInstruction(hintParent != null ? hintParent : hintRoot.transform,
            placementHintText, show ? instruction : null);
    }

    void StyleAndPositionPlacementHint(GameObject hintRoot)
    {
        if (hintRoot == null || placementHintText == null) return;
        RectTransform rootRect = hintRoot.transform as RectTransform;
        if (rootRect != null)
        {
            rootRect.anchorMin = new Vector2(0.5f, 0f);
            rootRect.anchorMax = new Vector2(0.5f, 0f);
            rootRect.pivot = new Vector2(0.5f, 0f);
            rootRect.anchoredPosition = new Vector2(0f, 120f);
            rootRect.sizeDelta = new Vector2(620f, 42f);
        }
        Image background = hintRoot.GetComponent<Image>();
        if (background != null)
        {
            background.color = HudTabColors.Strip;
            background.raycastTarget = false;
        }
        placementHintText.fontSize = 15f;
        placementHintText.enableAutoSizing = true;
        placementHintText.fontSizeMin = 12f;
        placementHintText.fontSizeMax = 15f;
        placementHintText.color = GameUITheme.TextPrimary;
        placementHintText.alignment = TextAlignmentOptions.Center;
        GameUITheme.ApplyTitleScreenFont(placementHintText);
    }

    bool IsCurrentDragRotationLocked()
    {
        ItemDefinition item = draggingMountedItem != null
            ? draggingMountedItem.itemDefinition
            : draggingObject != null ? draggingObject.GetComponent<PlacedBuildItem>()?.itemDefinition : null;
        return IsRotationLocked(item, draggingObject);
    }

    static bool IsRotationLocked(ItemDefinition item, GameObject instance)
    {
        if (instance != null
            && (instance.GetComponent<Register>() != null || instance.GetComponent<HeatLampStation>() != null))
            return true;
        if (item == null) return false;
        if (item.placementSurface == ItemDefinition.PlacementSurface.CustomerWall)
            return true;
        if (item.buildFunction == ItemDefinition.BuildFunction.Register)
            return true;
        return item.prefab != null && item.prefab.GetComponent<HeatLampStation>() != null;
    }

    /// <summary>Combined bounds of all renderers (or colliders) in world space.</summary>
    static Bounds GetCombinedBounds(GameObject obj)
    {
        var renderers = obj.GetComponentsInChildren<Renderer>();
        bool found = false;
        Bounds result = new Bounds(obj.transform.position, Vector3.one);
        if (renderers != null)
        {
            foreach (Renderer renderer in renderers)
            {
                CounterMountedItem mounted = renderer.GetComponentInParent<CounterMountedItem>();
                if (mounted != null && mounted.gameObject != obj) continue;
                if (!found) { result = renderer.bounds; found = true; }
                else result.Encapsulate(renderer.bounds);
            }
            if (found) return result;
        }
        var colliders = obj.GetComponentsInChildren<Collider>();
        if (colliders != null)
        {
            foreach (Collider collider in colliders)
            {
                CounterMountedItem mounted = collider.GetComponentInParent<CounterMountedItem>();
                if (mounted != null && mounted.gameObject != obj) continue;
                if (!found) { result = collider.bounds; found = true; }
                else result.Encapsulate(collider.bounds);
            }
            if (found) return result;
        }
        return new Bounds(obj.transform.position, Vector3.one);
    }

    /// <summary>World Y so the bottom of the object sits on floorY.</summary>
    static float GetYOnFloor(GameObject obj, float floorY)
    {
        Bounds b = GetCombinedBounds(obj);
        return floorY - b.min.y + obj.transform.position.y;
    }

    /// <summary>Effective footprint size for current drag rotation (90/270 swap X and Y).</summary>
    void GetEffectiveDragSize(out int sizeX, out int sizeY)
    {
        sizeX = Mathf.Max(1, dragFootprint != null ? dragFootprint.sizeX : 1);
        sizeY = Mathf.Max(1, dragFootprint != null ? dragFootprint.sizeY : 1);
        if (dragRotation == 1 || dragRotation == 3)
        {
            int t = sizeX;
            sizeX = sizeY;
            sizeY = t;
        }
    }

    /// <summary>Effective footprint size for current placement rotation (90/270 swap X and Y).</summary>
    void GetEffectivePlacementSize(out int sizeX, out int sizeY)
    {
        sizeX = 1;
        sizeY = 1;
        if (placingItem == null) return;
        var fp = placingItem.prefab != null
            ? placingItem.prefab.GetComponent<BuildFootprint>()
            : null;
        int itemSizeX = Mathf.Max(1, placingItem.footprintX);
        int itemSizeY = Mathf.Max(1, placingItem.footprintY);
        int prefabSizeX = fp != null ? Mathf.Max(1, fp.sizeX) : 1;
        int prefabSizeY = fp != null ? Mathf.Max(1, fp.sizeY) : 1;
        // Keep the item definition and prefab in agreement. This also prevents
        // an older MK2 prefab footprint from collapsing a two-tile station to 1x1.
        sizeX = Mathf.Max(itemSizeX, prefabSizeX);
        sizeY = Mathf.Max(itemSizeY, prefabSizeY);
        if (placementRotation == 1 || placementRotation == 3)
        {
            int t = sizeX;
            sizeX = sizeY;
            sizeY = t;
        }
    }

    bool TryGetHoveredCell(out int x, out int y, out bool placementValid)
    {
        x = y = 0;
        placementValid = false;
        if (grid == null || grid.Nodes == null || !TryGetFloorAimPoint(out Vector3 aim)) return false;
        int sizeX, sizeY;
        if (IsDragging) GetEffectiveDragSize(out sizeX, out sizeY);
        else GetEffectivePlacementSize(out sizeX, out sizeY);

        // Keep the ghost anchored to the cell under the cursor even when blocked.
        // The red preview communicates invalid placement without snapping elsewhere.
        int hoveredX = Mathf.RoundToInt((aim.x - grid.Origin.x) / grid.cellSize - sizeX * 0.5f);
        int hoveredY = Mathf.RoundToInt((aim.z - grid.Origin.z) / grid.cellSize - sizeY * 0.5f);
        StationInteractionTiles candidateHighlight = IsDragging
            ? draggingObject != null ? draggingObject.GetComponent<StationInteractionTiles>() : null
            : ghost != null ? ghost.GetComponent<StationInteractionTiles>() : null;
        Quaternion candidateRotation = IsDragging && draggingObject != null
            ? draggingObject.transform.rotation
            : ghost != null
                ? ghost.transform.rotation
                : Quaternion.Euler(placingItem != null
                    ? placingItem.placementEuler + Vector3.up * (placementRotation * 90f)
                    : Vector3.zero);

        if (hoveredX >= 0 && hoveredY >= 0
            && hoveredX <= grid.Width - sizeX && hoveredY <= grid.Height - sizeY)
        {
            Vector3 hoveredCenter = grid.GetFootprintCenter(hoveredX, hoveredY, sizeX, sizeY);
            float previewY = IsDragging && draggingObject != null
                ? GetYOnFloor(draggingObject, grid.Origin.y)
                : ghost != null ? GetYOnFloor(ghost, grid.Origin.y) : grid.Origin.y;
            hoveredCenter.y = previewY;
            x = hoveredX;
            y = hoveredY;
            placementValid = grid.CanPlaceWithInteractionHighlight(hoveredX, hoveredY,
                sizeX, sizeY, candidateHighlight, hoveredCenter, candidateRotation);
            return true;
        }

        // Preserve edge snapping when the cursor lies outside the build grid.
        // Keep the nearest cell visible even when occupied so the ghost can
        // communicate an invalid placement instead of vanishing.
        float bestDistance = float.PositiveInfinity;
        bool found = false;
        for (int cx = 0; cx <= grid.Width - sizeX; cx++)
            for (int cy = 0; cy <= grid.Height - sizeY; cy++)
            {
                Vector3 center = grid.GetFootprintCenter(cx, cy, sizeX, sizeY);
                if (ghost != null) center.y = ghost.transform.position.y;
                float distance = (new Vector2(center.x, center.z) - new Vector2(aim.x, aim.z)).sqrMagnitude;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                x = cx;
                y = cy;
                placementValid = grid.CanPlaceWithInteractionHighlight(cx, cy, sizeX, sizeY,
                    candidateHighlight, center, candidateRotation);
                found = true;
            }
        return found;
    }

    void SetPlacementPreviewValidity(GameObject preview, bool valid)
    {
        if (preview == null) return;
        if (!placementPreviewTintStates.TryGetValue(preview,
            out PlacementPreviewTintState state))
        {
            Renderer[] renderers = preview.GetComponentsInChildren<Renderer>(true);
            var originalBlocks = new MaterialPropertyBlock[renderers.Length];
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null) continue;
                MaterialPropertyBlock original = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(original);
                originalBlocks[i] = original;
            }
            state = new PlacementPreviewTintState
            {
                renderers = renderers,
                originalPropertyBlocks = originalBlocks
            };
            placementPreviewTintStates[preview] = state;
        }

        if (valid)
        {
            RestorePlacementPreviewTint(state);
            return;
        }
        if (state.tintApplied) return;

        var redTint = new Color(1f, 0.04f, 0.04f, 1f);
        for (int i = 0; i < state.renderers.Length; i++)
        {
            Renderer renderer = state.renderers[i];
            if (renderer == null) continue;
            Material[] materials = renderer.sharedMaterials;
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block);
            for (int materialIndex = 0; materialIndex < materials.Length; materialIndex++)
            {
                Material material = materials[materialIndex];
                if (material == null) continue;
                if (material.HasProperty(PreviewColorId)) block.SetColor(PreviewColorId, redTint);
                if (material.HasProperty(PreviewBaseColorId)) block.SetColor(PreviewBaseColorId, redTint);
                if (material.HasProperty(PreviewTintColorId)) block.SetColor(PreviewTintColorId, redTint);
                if (material.HasProperty(PreviewTintId)) block.SetColor(PreviewTintId, redTint);
            }
            renderer.SetPropertyBlock(block);
        }
        state.tintApplied = true;
    }

    static void RestorePlacementPreviewTint(PlacementPreviewTintState state)
    {
        if (state == null || !state.tintApplied
            || state.renderers == null || state.originalPropertyBlocks == null)
            return;
        int count = Mathf.Min(state.renderers.Length, state.originalPropertyBlocks.Length);
        for (int i = 0; i < count; i++)
        {
            Renderer renderer = state.renderers[i];
            if (renderer != null && state.originalPropertyBlocks[i] != null)
                renderer.SetPropertyBlock(state.originalPropertyBlocks[i]);
        }
        state.tintApplied = false;
    }

    void ReleasePlacementPreviewTint(GameObject preview)
    {
        if (preview == null) return;
        if (placementPreviewTintStates.TryGetValue(preview,
            out PlacementPreviewTintState state))
        {
            RestorePlacementPreviewTint(state);
            placementPreviewTintStates.Remove(preview);
        }
    }

    void SetPreviewVisible(GameObject preview, bool visible)
    {
        if (preview == null) return;
        if (previewVisibilityOwner != preview)
        {
            previewVisibilityOwner = preview;
            previewVisibilityRenderers = preview.GetComponentsInChildren<Renderer>(true);
            previewVisibilityOriginalStates = new bool[previewVisibilityRenderers.Length];
            for (int i = 0; i < previewVisibilityRenderers.Length; i++)
                previewVisibilityOriginalStates[i] = previewVisibilityRenderers[i] != null
                    && previewVisibilityRenderers[i].enabled;
            previewRenderersHidden = false;
        }

        if (visible == !previewRenderersHidden) return;
        for (int i = 0; i < previewVisibilityRenderers.Length; i++)
        {
            Renderer renderer = previewVisibilityRenderers[i];
            if (renderer == null) continue;
            if (visible)
                renderer.enabled = previewVisibilityOriginalStates[i];
            else
            {
                previewVisibilityOriginalStates[i] = renderer.enabled;
                renderer.enabled = false;
            }
        }
        previewRenderersHidden = !visible;
    }

    static bool IsPickupStationDefinition(ItemDefinition item) => item != null
        && item.stationFamily == "Pickup Station"
        && item.placementSurface == ItemDefinition.PlacementSurface.Floor;

    static bool IsGroundPickupStationObject(GameObject target)
    {
        if (target == null) return false;
        if (target.GetComponent<GroundPickupStationPlacement>() != null) return true;
        return IsPickupStationDefinition(target.GetComponent<PlacedBuildItem>()?.itemDefinition);
    }

    GroundPickupStationPlacement EnsureGroundPickupPlacement(GameObject target)
    {
        if (target == null) return null;
        GroundPickupStationPlacement placement = target.GetComponent<GroundPickupStationPlacement>();
        if (placement != null) return placement;

        ItemDefinition item = target.GetComponent<PlacedBuildItem>()?.itemDefinition;
        if (!IsPickupStationDefinition(item)
            || !TryFindGroundStationSlot(target.transform.position, out CounterSurface surface, out int slot)
            || !surface.OpenGroundStationSlot(slot))
            return null;

        placement = target.AddComponent<GroundPickupStationPlacement>();
        placement.BindSlot(surface, slot, item);
        return placement;
    }

    static bool TryFindGroundStationSlot(Vector3 center, out CounterSurface surface, out int slot)
    {
        CounterSurface[] surfaces = FindObjectsByType<CounterSurface>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < surfaces.Length; i++)
        {
            if (surfaces[i] != null && surfaces[i].TryGetGroundStationSlot(center, out slot))
            {
                surface = surfaces[i];
                return true;
            }
        }
        surface = null;
        slot = -1;
        return false;
    }

    bool TryGetGroundPickupTarget(out CounterSurface surface, out int slot)
    {
        surface = null;
        slot = -1;
        if (Camera.main != null)
        {
            Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
            RaycastHit[] hits = Physics.RaycastAll(ray, 500f, -1, QueryTriggerInteraction.Collide);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit hit in hits)
            {
                CounterSurface candidate = hit.collider.GetComponentInParent<CounterSurface>();
                if (candidate == null || !candidate.TryGetGroundStationSlot(hit.point, out int candidateSlot))
                    continue;
                surface = candidate;
                slot = candidateSlot;
                return true;
            }
        }

        // Keep floor aiming as a fallback when the cursor is beside the counter.
        if (!TryGetFloorAimPoint(out Vector3 aim)) return false;
        return TryFindGroundStationSlot(aim, out surface, out slot);
    }

    void TryPlaceGroundPickupStation(CounterSurface surface, int slot)
    {
        if (placingItem == null || surface == null || inventory == null) return;
        if (inventory.GetCount(placingItem) <= 0 && !pendingPurchaseForPlacement)
        {
            CancelPlacement();
            return;
        }
        if (!surface.OpenGroundStationSlot(slot))
        {
            Sfx.Play(SfxId.BuildPlaceFail);
            return;
        }
        if (!TryConsumePlacementItem())
        {
            surface.CloseGroundStationSlot(slot);
            return;
        }

        GameObject placed = Instantiate(placingItem.prefab);
        placed.transform.localScale = GetPlacementScale(placingItem);
        placed.transform.rotation = Quaternion.Euler(
            placingItem.placementEuler + Vector3.up * (placementRotation * 90f));
        ConfigurePlacedObject(placed, placingItem);
        ApplyRecommendedStationSetup(placed, placingItem);
        Vector3 position = surface.GetSlotWorldCenter(slot);
        placed.transform.position = position;
        position.y = GetYOnFloor(placed, grid != null ? grid.Origin.y : position.y);
        placed.transform.position = position;
        var placedMarker = placed.GetComponent<PlacedBuildItem>() ?? placed.AddComponent<PlacedBuildItem>();
        placedMarker.itemDefinition = placingItem;
        var groundPlacement = placed.GetComponent<GroundPickupStationPlacement>()
            ?? placed.AddComponent<GroundPickupStationPlacement>();
        groundPlacement.BindSlot(surface, slot, placingItem);
        if (grid != null) grid.ResyncOccupancyFromScene();

        var inventoryUi = FindObjectOfType<InventoryUI>();
        if (inventoryUi != null) inventoryUi.RefreshAll();
        Sfx.Play(SfxId.BuildPlace);
        PurchaseUndoManager.Ensure()?.NotifyStationPlaced(placingItem, placed);
        ConnectRecommendedStationFlow(placed);
        FinishPlacementIfNeeded();
    }

    bool TryGetFloorAimPoint(out Vector3 aim)
    {
        aim = Vector3.zero;
        if (Camera.main == null || grid == null) return false;
        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
        var floorPlane = new Plane(Vector3.up, new Vector3(0f, grid.Origin.y, 0f));
        if (!floorPlane.Raycast(ray, out float distance) || distance > 500f) return false;
        aim = ray.GetPoint(distance);
        return true;
    }
    bool TryGetHoveredCounter(out CounterSurface surface, out int slot, bool requireAvailable)
    {
        surface = null;
        slot = -1;
        if (Camera.main == null) return false;

        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
        RaycastHit[] hits = Physics.RaycastAll(ray, 500f, -1);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            CounterSurface candidate = hit.collider.GetComponentInParent<CounterSurface>();
            if (candidate == null) continue;
            if (requireAvailable && !candidate.IsAvailable) continue;
            int span = placingItem != null
                ? Mathf.Max(1, placingItem.counterSlotSpan)
                : draggingMountedItem != null && draggingMountedItem.itemDefinition != null
                    ? Mathf.Max(1, draggingMountedItem.itemDefinition.counterSlotSpan)
                    : 1;
            int candidateSlot = candidate.GetNearestAvailableSlot(hit.point, span);
            if (candidateSlot < 0) continue;
            surface = candidate;
            slot = candidateSlot;
            return true;
        }

        // A wall or floor click near a counter snaps to its nearest free slot.
        if (!TryGetFloorAimPoint(out Vector3 aim)) return false;
        int requiredSpan = placingItem != null ? Mathf.Max(1, placingItem.counterSlotSpan)
            : draggingMountedItem != null && draggingMountedItem.itemDefinition != null
                ? Mathf.Max(1, draggingMountedItem.itemDefinition.counterSlotSpan) : 1;
        float bestDistance = float.PositiveInfinity;
        foreach (var candidate in FindObjectsByType<CounterSurface>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (ghost != null && candidate.transform.IsChildOf(ghost.transform)) continue;
            if (draggingObject != null && candidate.transform.IsChildOf(draggingObject.transform)) continue;
            if (requireAvailable && !candidate.IsAvailable) continue;
            int candidateSlot = candidate.GetNearestAvailableSlot(aim, requiredSpan);
            if (candidateSlot < 0) continue;
            Vector3 center = candidate.GetSlotWorldCenter(candidateSlot, requiredSpan);
            float distance = (new Vector2(center.x, center.z) - new Vector2(aim.x, aim.z)).sqrMagnitude;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            surface = candidate;
            slot = candidateSlot;
        }
        return surface != null;
    }

    static void PositionOnCounter(GameObject obj, ItemDefinition item, CounterSurface surface, int slot, int rotation)
    {
        if (obj == null || item == null || surface == null) return;
        obj.transform.SetParent(null, true);
        obj.transform.localScale = GetPlacementScale(item);
        obj.transform.rotation = surface.transform.rotation
            * Quaternion.Euler(item.placementEuler + Vector3.up * (rotation * 90f));
        Vector3 mountPosition = surface.GetMountPosition(
            obj, slot, Mathf.Max(1, item.counterSlotSpan), item.counterEmbedDepth)
            + surface.transform.TransformVector(item.counterLocalOffset);
        if (item.useFixedCounterY) mountPosition.y = item.fixedCounterY;
        obj.transform.position = mountPosition;
    }

    /// <summary>Clamp (x,y) so that footprint (sizeX, sizeY) fits fully inside the grid.</summary>
    void ClampPlacementOrigin(ref int x, ref int y, int sizeX, int sizeY)
    {
        if (grid == null) return;
        x = Mathf.Clamp(x, 0, grid.Width - sizeX);
        y = Mathf.Clamp(y, 0, grid.Height - sizeY);
    }

    /// <summary>Get footprint origin (bottom-left cell) from an object's world position (center) and effective size.</summary>
    bool GetFootprintOriginFromCenter(Vector3 worldCenter, int sizeX, int sizeY, out int originX, out int originY)
    {
        originX = 0;
        originY = 0;
        if (grid == null) return false;
        float cx = (worldCenter.x - grid.Origin.x) / grid.cellSize;
        float cy = (worldCenter.z - grid.Origin.z) / grid.cellSize;
        originX = Mathf.RoundToInt(cx - sizeX * 0.5f);
        originY = Mathf.RoundToInt(cy - sizeY * 0.5f);
        return originX >= 0 && originX + sizeX <= grid.Width && originY >= 0 && originY + sizeY <= grid.Height;
    }

    bool TryBeginBoxSelection()
    {
        if (GetStationUnderPointer() != null
            || !TryGetFloorAimPoint(out Vector3 aim)
            || !grid.WorldToCell(aim, out int cellX, out int cellY))
            return false;

        Node node = grid.Nodes != null ? grid.Nodes[cellX, cellY] : null;
        if (node == null || !node.walkable || node.occupied
            || node.interactionBuildReservationCount > 0)
            return false;

        boxSelectionPending = true;
        boxSelectionActive = false;
        boxSelectionAdditive = IsAdditiveSelectionModifierDown();
        boxSelectionStart = Input.mousePosition;
        return true;
    }

    void UpdateBoxSelectionGesture()
    {
        if (!boxSelectionPending && !boxSelectionActive) return;

        Vector2 current = Input.mousePosition;
        if (Input.GetMouseButton(0))
        {
            if (!boxSelectionActive
                && (current - boxSelectionStart).sqrMagnitude >= 64f)
            {
                boxSelectionPending = false;
                boxSelectionActive = true;
                EnsureBoxSelectionVisuals();
                if (boxSelectionCanvas != null)
                    boxSelectionCanvas.gameObject.SetActive(true);
            }

            if (boxSelectionActive)
                UpdateBoxSelectionVisual(current);
            return;
        }

        if (!Input.GetMouseButtonUp(0))
        {
            CancelBoxSelection();
            return;
        }

        if (boxSelectionActive)
        {
            UpdateBoxSelectionVisual(current);
            ApplyBoxSelection();
        }
        else if (!boxSelectionAdditive)
            ClearStationSelection();

        CancelBoxSelection();
    }

    void EnsureBoxSelectionVisuals()
    {
        if (boxSelectionCanvas != null) return;

        GameObject canvasObject = new GameObject("StationDragSelectionCanvas",
            typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        boxSelectionCanvas = canvasObject.GetComponent<Canvas>();
        boxSelectionCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        boxSelectionCanvas.overrideSorting = true;
        boxSelectionCanvas.sortingOrder = 3100;
        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;

        GameObject boxObject = new GameObject("SelectionArea",
            typeof(RectTransform), typeof(Image), typeof(Outline));
        boxObject.transform.SetParent(canvasObject.transform, false);
        boxSelectionRect = boxObject.GetComponent<RectTransform>();
        boxSelectionRect.anchorMin = boxSelectionRect.anchorMax = new Vector2(0.5f, 0.5f);
        boxSelectionRect.pivot = new Vector2(0.5f, 0.5f);
        boxSelectionImage = boxObject.GetComponent<Image>();
        boxSelectionImage.color = new Color32(92, 211, 143, 38);
        boxSelectionImage.raycastTarget = false;
        Outline outline = boxObject.GetComponent<Outline>();
        outline.effectColor = new Color32(105, 239, 159, 235);
        outline.effectDistance = new Vector2(2f, -2f);
        outline.useGraphicAlpha = true;
        canvasObject.SetActive(false);
    }

    void UpdateBoxSelectionVisual(Vector2 current)
    {
        if (boxSelectionRect == null) return;
        Vector2 min = Vector2.Min(boxSelectionStart, current);
        Vector2 max = Vector2.Max(boxSelectionStart, current);
        boxSelectionRect.anchoredPosition = (min + max) * 0.5f
            - new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        boxSelectionRect.sizeDelta = max - min;
    }

    void ApplyBoxSelection()
    {
        Camera camera = Camera.main;
        if (camera == null) return;
        Vector2 current = Input.mousePosition;
        Rect selectionRect = Rect.MinMaxRect(
            Mathf.Min(boxSelectionStart.x, current.x),
            Mathf.Min(boxSelectionStart.y, current.y),
            Mathf.Max(boxSelectionStart.x, current.x),
            Mathf.Max(boxSelectionStart.y, current.y));

        CollectBoxSelectionCandidates();
        if (!boxSelectionAdditive)
            ClearStationSelection();

        int added = 0;
        for (int i = 0; i < boxSelectionCandidates.Count; i++)
        {
            GameObject candidate = boxSelectionCandidates[i];
            if (candidate == null || selectedObjects.Contains(candidate)
                || !GetProjectedSelectionBounds(candidate, camera, out Rect stationRect)
                || !selectionRect.Overlaps(stationRect))
                continue;

            selectedObjects.Add(candidate);
            StationSelectionHighlight.EnsureOn(candidate)?.SetSelected(true);
            added++;
        }

        if (added > 0) Sfx.Play(SfxId.UiClick);
        actionBar?.Refresh();
        postTutorialActionMenu?.Refresh();
    }

    void CollectBoxSelectionCandidates()
    {
        boxSelectionCandidates.Clear();
        boxSelectionCandidateSet.Clear();

        PlacedBuildItem[] placedItems = FindObjectsByType<PlacedBuildItem>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (PlacedBuildItem placed in placedItems)
            AddBoxSelectionCandidate(placed != null ? placed.gameObject : null);

        CounterMountedItem[] mountedItems = FindObjectsByType<CounterMountedItem>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (CounterMountedItem mounted in mountedItems)
            AddBoxSelectionCandidate(mounted != null ? mounted.gameObject : null);

        GroundPickupStationPlacement[] pickupStations = FindObjectsByType<GroundPickupStationPlacement>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (GroundPickupStationPlacement pickup in pickupStations)
            AddBoxSelectionCandidate(pickup != null ? pickup.gameObject : null);
    }

    void AddBoxSelectionCandidate(GameObject candidate)
    {
        if (candidate == null) return;

        StationNode stationNode = FindStationOnBuildObject(candidate);
        CounterMountedItem mounted = candidate.GetComponent<CounterMountedItem>();
        bool isStation = stationNode != null
            || candidate.GetComponent<GroundPickupStationPlacement>() != null
            || (mounted != null && inventory != null
                && inventory.IsStationItemDefinition(mounted.itemDefinition));
        if (!isStation) return;

        PlacedBuildItem placed = candidate.GetComponent<PlacedBuildItem>();
        GameObject root = placed != null ? placed.gameObject : candidate;
        if (boxSelectionCandidateSet.Add(root))
            boxSelectionCandidates.Add(root);
    }

    static bool GetProjectedSelectionBounds(GameObject target, Camera camera, out Rect screenRect)
    {
        screenRect = default;
        if (target == null || camera == null) return false;

        Renderer[] renderers = target.GetComponentsInChildren<Renderer>(true);
        bool hasBounds = false;
        Bounds worldBounds = default;
        foreach (Renderer renderer in renderers)
        {
            if (renderer == null || !renderer.enabled) continue;
            if (!hasBounds)
            {
                worldBounds = renderer.bounds;
                hasBounds = true;
            }
            else
                worldBounds.Encapsulate(renderer.bounds);
        }

        if (!hasBounds)
        {
            Collider[] colliders = target.GetComponentsInChildren<Collider>(true);
            foreach (Collider collider in colliders)
            {
                if (collider == null || !collider.enabled) continue;
                if (!hasBounds)
                {
                    worldBounds = collider.bounds;
                    hasBounds = true;
                }
                else
                    worldBounds.Encapsulate(collider.bounds);
            }
        }

        if (!hasBounds)
        {
            Vector3 point = camera.WorldToScreenPoint(target.transform.position);
            if (point.z <= 0f) return false;
            screenRect = new Rect(point.x - 8f, point.y - 8f, 16f, 16f);
            return true;
        }

        Vector3 center = worldBounds.center;
        Vector3 extents = worldBounds.extents;
        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;
        for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
                for (int z = -1; z <= 1; z += 2)
                {
                    Vector3 projected = camera.WorldToScreenPoint(center + Vector3.Scale(
                        extents, new Vector3(x, y, z)));
                    if (projected.z <= 0f) continue;
                    minX = Mathf.Min(minX, projected.x);
                    minY = Mathf.Min(minY, projected.y);
                    maxX = Mathf.Max(maxX, projected.x);
                    maxY = Mathf.Max(maxY, projected.y);
                }

        if (float.IsInfinity(minX) || float.IsInfinity(minY)) return false;
        screenRect = Rect.MinMaxRect(minX, minY, maxX, maxY);
        return true;
    }

    void CancelBoxSelection()
    {
        boxSelectionPending = false;
        boxSelectionActive = false;
        if (boxSelectionCanvas != null)
            boxSelectionCanvas.gameObject.SetActive(false);
    }

    static bool IsAdditiveSelectionModifierDown() => Input.GetKey(KeyCode.LeftShift)
        || Input.GetKey(KeyCode.RightShift) || Input.GetKey(KeyCode.LeftControl)
        || Input.GetKey(KeyCode.RightControl);

    void TrySelectStation()
    {
        GameObject target = GetStationUnderPointer();
        bool additive = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
            || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

        if (target == null)
        {
            if (!additive)
                ClearStationSelection();
            lastEditClickId = 0;
            return;
        }

        int targetId = target.GetInstanceID();
        float clickTime = Time.unscaledTime;
        bool doubleClick = !additive && targetId == lastEditClickId
            && clickTime - lastEditClickTime <= EditDoubleClickSeconds;
        lastEditClickId = additive || doubleClick ? 0 : targetId;
        lastEditClickTime = clickTime;

        if (doubleClick)
        {
            if (!selectedObjects.Contains(target))
            {
                ClearStationSelection();
                selectedObjects.Add(target);
                StationSelectionHighlight.EnsureOn(target)?.SetSelected(true);
            }

            BeginMoveSelected();
            return;
        }

        if (selectedObjects.Contains(target))
        {
            if (additive)
                RemoveFromSelection(target);
            else
                actionBar?.Refresh();
            return;
        }

        if (!additive) ClearStationSelection();

        selectedObjects.Add(target);
        StationSelectionHighlight.EnsureOn(target)?.SetSelected(true);
        actionBar?.Refresh();
        if (additive)
        {
            Sfx.Play(SfxId.UiClick);
            return;
        }
        Sfx.Play(SfxId.UiClick);
    }

    public void SelectStationForUnifiedWorkspace(GameObject station)
    {
        if (!MainHudTabs.IsKitchenWorkspaceOpen || IsDragging || IsPlacing) return;
        if (station == null)
        {
            ClearStationSelection();
            lastEditClickId = 0;
            return;
        }

        PlacedBuildItem placedMarker = station.GetComponentInParent<PlacedBuildItem>();
        if (placedMarker != null)
            station = placedMarker.gameObject;

        bool additive = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
            || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        int targetId = station.GetInstanceID();
        float clickTime = Time.unscaledTime;
        bool doubleClick = !additive && targetId == lastEditClickId
            && clickTime - lastEditClickTime <= EditDoubleClickSeconds;
        lastEditClickId = additive || doubleClick ? 0 : targetId;
        lastEditClickTime = clickTime;

        if (doubleClick)
        {
            if (!selectedObjects.Contains(station))
            {
                ClearStationSelection();
                selectedObjects.Add(station);
                StationSelectionHighlight.EnsureOn(station)?.SetSelected(true);
            }
            BeginMoveSelected();
            return;
        }

        if (selectedObjects.Contains(station))
        {
            if (additive)
                RemoveFromSelection(station);
            else
                actionBar?.Refresh();
            postTutorialActionMenu?.Refresh();
            return;
        }

        if (!additive) ClearStationSelection();
        selectedObjects.Add(station);
        StationSelectionHighlight.EnsureOn(station)?.SetSelected(true);
        actionBar?.Refresh();
        postTutorialActionMenu?.Refresh();
    }

    GameObject GetStationUnderPointer()
    {
        if (Camera.main == null) return null;
        // Build mode can move objects while the simulation is paused, so Unity may
        // still have their colliders at the previous pose until another physics
        // step runs. Refresh before querying them so selection follows the prefab.
        Physics.SyncTransforms();
        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
        // Selection also needs the counter's trigger collider so a pickup station
        // can be targeted through the counter tile directly above its floor slot.
        RaycastHit[] hits = Physics.RaycastAll(ray, 500f, -1, QueryTriggerInteraction.Collide);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            CounterSurface surface = hit.collider.GetComponentInParent<CounterSurface>();
            if (surface != null
                && surface.TryGetGroundStationSlotAtPosition(hit.point, out int groundSlot))
            {
                GroundPickupStationPlacement groundStation = surface.GetGroundStationAtSlot(groundSlot);
                if (groundStation != null) return groundStation.gameObject;

                // Older placed stations may not have the runtime slot marker yet.
                // Resolve them by their saved world position so they remain movable
                // after switching to the counter opening placement system.
                GameObject legacyGroundStation = FindGroundPickupStationAtSlot(surface, groundSlot);
                if (legacyGroundStation != null) return legacyGroundStation;
            }

            CustomerWallDoor door = hit.collider.GetComponentInParent<CustomerWallDoor>();
            if (door != null) return door.gameObject;
            GroundPickupStationPlacement groundPickup = hit.collider.GetComponentInParent<GroundPickupStationPlacement>();
            if (groundPickup != null) return groundPickup.gameObject;
            CounterMountedItem mounted = hit.collider.GetComponentInParent<CounterMountedItem>();
            if (mounted != null) return mounted.gameObject;
            if (IsInteractionHighlightCollider(hit.collider))
                continue;
            BuildFootprint footprint = hit.collider.GetComponentInParent<BuildFootprint>();
            StationNode stationOnHit = hit.collider.GetComponentInParent<StationNode>();
            if (footprint != null && footprint.gameObject != ghost && stationOnHit == null)
                return footprint.gameObject;

            if (stationOnHit != null)
            {
                PlacedBuildItem marker = stationOnHit.GetComponentInParent<PlacedBuildItem>();
                return marker != null ? marker.gameObject : stationOnHit.gameObject;
            }

            PlacedBuildItem placed = hit.collider.GetComponentInParent<PlacedBuildItem>();
            if (placed != null && placed.itemDefinition != null
                && placed.itemDefinition.placementSurface == ItemDefinition.PlacementSurface.Floor)
                return placed.gameObject;
        }

        // Preserve footprint targeting for non-station build objects, which do
        // not have a dedicated model collider on every prefab.
        if (TryGetFloorAimPoint(out Vector3 aim) && grid.WorldToCell(aim, out int cellX, out int cellY))
        {
            PlacedBuildItem[] placedItems = FindObjectsByType<PlacedBuildItem>(
                FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (PlacedBuildItem placed in placedItems)
            {
                if (placed == null || placed.gameObject == ghost || placed.itemDefinition == null
                    || placed.itemDefinition.placementSurface != ItemDefinition.PlacementSurface.Floor)
                    continue;
                if (FindStationOnBuildObject(placed.gameObject) != null) continue;
                BuildFootprint footprint = placed.GetComponent<BuildFootprint>();
                if (footprint == null)
                {
                    footprint = placed.gameObject.AddComponent<BuildFootprint>();
                    footprint.EnsureAtLeast(placed.itemDefinition);
                }
                if (FootprintContainsCell(placed.gameObject, footprint, cellX, cellY))
                    return placed.gameObject;
            }

            BuildFootprint[] footprints = FindObjectsByType<BuildFootprint>(
                FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (BuildFootprint footprint in footprints)
            {
                if (footprint == null || footprint.gameObject == ghost) continue;
                if (FindStationOnBuildObject(footprint.gameObject) != null) continue;
                if (FootprintContainsCell(footprint.gameObject, footprint, cellX, cellY))
                    return footprint.gameObject;
            }
        }
        return null;
    }

    static StationNode FindStationOnBuildObject(GameObject root)
    {
        if (root == null) return null;
        StationNode node = root.GetComponent<StationNode>()
            ?? root.GetComponentInChildren<StationNode>(true);
        if (node != null) return node;
        Component station = root.GetComponentInChildren<FreezerStation>(true);
        if (station == null) station = root.GetComponentInChildren<GrillStation>(true);
        if (station == null) station = root.GetComponentInChildren<PantryStation>(true);
        if (station == null) station = root.GetComponentInChildren<AssemblyStation>(true);
        if (station == null) station = root.GetComponentInChildren<CuttingStation>(true);
        if (station == null) station = root.GetComponentInChildren<FryerStation>(true);
        if (station == null) station = root.GetComponentInChildren<DrinkStation>(true);
        if (station == null) station = root.GetComponentInChildren<HeatLampStation>(true);
        if (station == null) station = root.GetComponentInChildren<Register>(true);
        return station != null ? StationNode.EnsureOn(station.gameObject) : null;
    }

    static bool IsInteractionHighlightCollider(Collider collider)
    {
        if (collider == null) return false;
        StationInteractionTiles tiles = collider.GetComponentInParent<StationInteractionTiles>();
        Transform highlight = tiles != null && tiles.buildModeHighlight != null
            ? tiles.buildModeHighlight.transform : null;
        return highlight != null
            && (collider.transform == highlight || collider.transform.IsChildOf(highlight));
    }

    /// <summary>Resolve the same placed object Build mode targets under the pointer.</summary>
    public GameObject GetBuildObjectUnderPointer()
    {
        return GetStationUnderPointer();
    }

    bool FootprintContainsCell(GameObject root, BuildFootprint footprint, int cellX, int cellY)
    {
        if (root == null || footprint == null) return false;
        GetPlacedFootprint(root, footprint,
            out int x, out int y, out int width, out int height, out _);
        return x >= 0 && cellX >= x && cellX < x + width
            && cellY >= y && cellY < y + height;
    }

    static GameObject FindGroundPickupStationAtSlot(CounterSurface surface, int slot)
    {
        if (surface == null || slot < 0) return null;

        CounterMountedItem[] mountedItems = FindObjectsByType<CounterMountedItem>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (CounterMountedItem mounted in mountedItems)
        {
            if (mounted == null || mounted.surface != surface) continue;
            if (mounted.itemDefinition == null
                || mounted.itemDefinition.stationFamily != "Pickup Station") continue;
            int span = Mathf.Max(1, mounted.itemDefinition.counterSlotSpan);
            if (slot >= mounted.slotIndex && slot < mounted.slotIndex + span)
                return mounted.gameObject;
        }

        PlacedBuildItem[] placedItems = FindObjectsByType<PlacedBuildItem>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (PlacedBuildItem placed in placedItems)
        {
            if (placed == null || !IsPickupStationDefinition(placed.itemDefinition)) continue;
            if (surface.TryGetGroundStationSlotAtPosition(placed.transform.position, out int placedSlot)
                && placedSlot == slot)
                return placed.gameObject;
        }

        return null;
    }

    public void BeginMoveSelected()
    {
        if (IsStationEditingLocked) return;
        CleanupSelection();
        if (selectedObjects.Count == 0 || IsDragging || IsPlacing) return;
        if (HasFixedDoorSelected)
        {
            Sfx.Play(SfxId.UiError);
            ShowStationActionMessage("The entrance door cannot be moved");
            return;
        }
        if (selectedObjects.Count == 1) BeginSingleDrag(selectedObjects[0]);
        else BeginGroupMove();
        actionBar?.Refresh();
    }

    void BeginSingleDrag(GameObject target)
    {
        if (target == null) return;
        CustomerWallDoor wallDoor = target.GetComponent<CustomerWallDoor>();
        if (wallDoor != null)
        {
            Sfx.Play(SfxId.UiError);
            return;
        }

        // Preserve the original counter-mounted move path for stations placed
        // before pickup stations switched to ground slots. Those objects may still
        // have a floor ItemDefinition after the asset update, but their occupied
        // counter slot must be released through CounterMountedItem.surface.
        CounterMountedItem legacyMounted = target.GetComponent<CounterMountedItem>();
        if (legacyMounted != null)
        {
            Register activeRegister = legacyMounted.GetComponent<Register>();
            if (activeRegister != null && activeRegister.QueueCount + activeRegister.PickupCount > 0)
            {
                Sfx.Play(SfxId.UiError);
                return;
            }
            grid?.ReleaseInteractionHighlightForPlacement(
                target.GetComponent<StationInteractionTiles>());
            draggingObject = target;
            draggingMountedItem = legacyMounted;
            dragOriginalSurface = legacyMounted.surface;
            dragOriginalSlot = legacyMounted.slotIndex;
            dragOriginalPosition = target.transform.position;
            dragOriginalWorldRotation = target.transform.rotation;
            float authoredY = legacyMounted.itemDefinition != null ? legacyMounted.itemDefinition.placementEuler.y : 0f;
            float surfaceY = dragOriginalSurface != null ? dragOriginalSurface.transform.eulerAngles.y : 0f;
            float relativeY = Mathf.DeltaAngle(surfaceY + authoredY, target.transform.eulerAngles.y);
            dragRotation = (Mathf.RoundToInt(relativeY / 90f) % 4 + 4) % 4;
            if (IsRotationLocked(legacyMounted.itemDefinition, target)) dragRotation = 0;
            if (dragOriginalSurface != null) dragOriginalSurface.Release(legacyMounted);
            target.transform.SetParent(null, true);
            SetDraggedObjectHighlighted(target);
            SetHint(true, true);
            Sfx.Play(SfxId.BuildPickup);
            return;
        }

        GroundPickupStationPlacement groundPickup = EnsureGroundPickupPlacement(target);
        if (groundPickup != null)
        {
            BuildFootprint footprint = target.GetComponent<BuildFootprint>();
            ItemDefinition item = groundPickup.GetItemDefinition();
            if (footprint == null && item != null)
            {
                footprint = target.AddComponent<BuildFootprint>();
                footprint.sizeX = Mathf.Max(1, item.footprintX);
                footprint.sizeY = Mathf.Max(1, item.footprintY);
            }
            if (footprint == null || grid == null) return;

            grid.ReleaseInteractionHighlightForPlacement(
                target.GetComponent<StationInteractionTiles>());

            int x = -1;
            int y = -1;
            int sizeX = Mathf.Max(1, footprint.sizeX);
            int sizeY = Mathf.Max(1, footprint.sizeY);
            GetPlacedFootprint(target, footprint, out int placedX, out int placedY,
                out sizeX, out sizeY, out _);
            if (placedX >= 0)
            {
                x = placedX;
                y = placedY;
            }

            draggingObject = target;
            dragFootprint = footprint;
            draggingGroundPickupStation = groundPickup;
            dragOriginalGroundPickupSurface = groundPickup.surface;
            dragOriginalGroundPickupSlot = groundPickup.slotIndex;
            dragOriginalPosition = target.transform.position;
            dragOriginalWorldRotation = target.transform.rotation;
            dragOrigX = x;
            dragOrigY = y;
            float authoredY = item != null ? item.placementEuler.y : 0f;
            dragRotation = (Mathf.RoundToInt(
                Mathf.DeltaAngle(authoredY, target.transform.eulerAngles.y) / 90f) % 4 + 4) % 4;
            groundPickup.ReleaseSlot();
            if (x >= 0 && y >= 0) grid.SetOccupied(x, y, sizeX, sizeY, false);
            SetDraggedObjectHighlighted(target);
            SetHint(true, true);
            Sfx.Play(SfxId.BuildPickup);
            return;
        }

        BuildFootprint fp = target.GetComponent<BuildFootprint>();
        if (fp == null)
        {
            // Older or imported station prefabs may be missing the runtime
            // footprint added by ConfigurePlacedObject. Rebuild it from the
            // placed item metadata so every floor station remains movable.
            ItemDefinition definition = target.GetComponent<PlacedBuildItem>()?.itemDefinition;
            if (definition != null
                && definition.placementSurface == ItemDefinition.PlacementSurface.Floor)
            {
                fp = target.AddComponent<BuildFootprint>();
                fp.EnsureAtLeast(definition);
            }
            else if (target.GetComponent<StationNode>() != null)
            {
                fp = target.AddComponent<BuildFootprint>();
            }
        }
        if (fp == null) return;
        CounterSurface counter = target.GetComponent<CounterSurface>();
        if (counter != null && !counter.IsAvailable)
        {
            Sfx.Play(SfxId.UiError);
            return;
        }
        GetPlacedFootprint(target, fp, out int ox, out int oy, out int sx, out int sy, out int rot);
        if (ox < 0) return;
        grid.ReleaseInteractionHighlightForPlacement(
            target.GetComponent<StationInteractionTiles>());
        grid.SetOccupied(ox, oy, sx, sy, false);
        draggingObject = target;
        dragFootprint = fp;
        dragOriginalPosition = target.transform.position;
        dragOriginalWorldRotation = target.transform.rotation;
        dragOrigX = ox;
        dragOrigY = oy;
        dragRotation = dragOrigRotation = rot;
        SetDraggedObjectHighlighted(target);
        SetHint(true, true);
        Sfx.Play(SfxId.BuildPickup);
    }

    void GetPlacedFootprint(GameObject root, BuildFootprint fp, out int x, out int y,
        out int sizeX, out int sizeY, out int rotation)
    {
        if (fp != null) fp.EnsureMatchesPlacedItem();
        GetFootprintAtCurrentPose(root, fp, out x, out y, out sizeX, out sizeY, out rotation);
    }

    void GetFootprintAtCurrentPose(GameObject root, BuildFootprint fp, out int x, out int y,
        out int sizeX, out int sizeY, out int rotation)
    {
        rotation = (Mathf.RoundToInt(root.transform.eulerAngles.y / 90f) % 4 + 4) % 4;
        sizeX = Mathf.Max(1, fp.sizeX);
        sizeY = Mathf.Max(1, fp.sizeY);
        if (rotation == 1 || rotation == 3) { int t = sizeX; sizeX = sizeY; sizeY = t; }
        if (!GetFootprintOriginFromCenter(root.transform.position, sizeX, sizeY, out x, out y))
            x = y = -1;
    }

    void BeginGroupMove()
    {
        groupMoveMembers.Clear();
        int anchorX = int.MaxValue;
        int anchorY = int.MaxValue;

        foreach (GameObject root in selectedObjects)
        {
            BuildFootprint fp = root != null ? root.GetComponent<BuildFootprint>() : null;
            CounterSurface counter = root != null ? root.GetComponent<CounterSurface>() : null;
            if (fp == null || root.GetComponent<CounterMountedItem>() != null
                || root.GetComponent<CustomerWallDoor>() != null
                || (counter != null && !counter.IsAvailable))
            {
                groupMoveMembers.Clear();
                Sfx.Play(SfxId.UiError);
                ShowStationActionMessage("Group Move supports available floor stations");
                return;
            }

            GetPlacedFootprint(root, fp, out int x, out int y, out int sx, out int sy, out _);
            if (x < 0)
            {
                groupMoveMembers.Clear();
                Sfx.Play(SfxId.UiError);
                return;
            }
            anchorX = Mathf.Min(anchorX, x);
            anchorY = Mathf.Min(anchorY, y);
            groupMoveMembers.Add(new GroupMoveMember
            {
                root = root,
                footprint = fp,
                originalX = x,
                originalY = y,
                sizeX = sx,
                sizeY = sy,
                originalPosition = root.transform.position,
                originalRotation = root.transform.rotation
            });
        }

        foreach (GroupMoveMember member in groupMoveMembers)
        {
            member.offsetX = member.originalX - anchorX;
            member.offsetY = member.originalY - anchorY;
            grid.ReleaseInteractionHighlightForPlacement(
                member.root.GetComponent<StationInteractionTiles>());
            grid.SetOccupied(member.originalX, member.originalY, member.sizeX, member.sizeY, false);
        }
        SetHint(true, true);
        actionBar?.Refresh();
        Sfx.Play(SfxId.BuildPickup);
    }

    void UpdateGroupMove()
    {
        if (!TryGetFloorAimPoint(out Vector3 aim)) return;

        int groupWidth = 1;
        int groupHeight = 1;
        foreach (GroupMoveMember member in groupMoveMembers)
        {
            groupWidth = Mathf.Max(groupWidth, member.offsetX + member.sizeX);
            groupHeight = Mathf.Max(groupHeight, member.offsetY + member.sizeY);
        }

        int anchorX = Mathf.RoundToInt((aim.x - grid.Origin.x) / grid.cellSize - groupWidth * 0.5f);
        int anchorY = Mathf.RoundToInt((aim.z - grid.Origin.z) / grid.cellSize - groupHeight * 0.5f);
        anchorX = Mathf.Clamp(anchorX, 0, Mathf.Max(0, grid.Width - groupWidth));
        anchorY = Mathf.Clamp(anchorY, 0, Mathf.Max(0, grid.Height - groupHeight));

        foreach (GroupMoveMember member in groupMoveMembers)
        {
            int x = anchorX + member.offsetX;
            int y = anchorY + member.offsetY;
            grid.ReleaseInteractionHighlightForPlacement(
                member.root.GetComponent<StationInteractionTiles>());
            Vector3 pos = grid.GetFootprintCenter(x, y, member.sizeX, member.sizeY);
            pos.y = GetYOnFloor(member.root, grid.Origin.y);
            member.root.transform.position = pos;
        }

        foreach (GroupMoveMember member in groupMoveMembers)
            grid.ReserveInteractionHighlightForPlacement(
                member.root.GetComponent<StationInteractionTiles>());

        bool valid = true;
        foreach (GroupMoveMember member in groupMoveMembers)
        {
            int x = anchorX + member.offsetX;
            int y = anchorY + member.offsetY;
            StationInteractionTiles tile = member.root.GetComponent<StationInteractionTiles>();
            if (grid.CanPlaceWithInteractionHighlight(x, y, member.sizeX, member.sizeY,
                tile, member.root.transform.position, member.root.transform.rotation, tile)
                && !InteractionHighlightOverlapsGroupFootprint(member)) continue;
            valid = false;
            break;
        }
        foreach (GroupMoveMember member in groupMoveMembers)
            SetPlacementPreviewValidity(member.root, valid);
        if (!valid)
        {
            if (Input.GetMouseButtonDown(0)) Sfx.Play(SfxId.BuildPlaceFail);
            return;
        }

        if (!Input.GetMouseButtonDown(0)) return;
        bool stationMoved = false;
        List<GameObject> movedStations = new List<GameObject>();
        foreach (GroupMoveMember member in groupMoveMembers)
        {
            grid.SetOccupied(anchorX + member.offsetX, anchorY + member.offsetY,
                member.sizeX, member.sizeY, true);
            grid.ReserveInteractionHighlightForPlacement(
                member.root.GetComponent<StationInteractionTiles>());
            ReleasePlacementPreviewTint(member.root);
            bool memberMoved = member.root.GetComponent<StationNode>() != null
                && (anchorX + member.offsetX != member.originalX
                    || anchorY + member.offsetY != member.originalY);
            if (memberMoved)
            {
                stationMoved = true;
                movedStations.Add(member.root);
            }
        }
        Physics.SyncTransforms();
        groupMoveMembers.Clear();
        if (stationMoved)
            TutorialVoiceEvents.Raise(TutorialVoiceEventId.StationRepositioned, movedStations);
        SetHint(IsPlacing);
        actionBar?.Refresh();
        Sfx.Play(SfxId.BuildPlace);
    }

    bool InteractionHighlightOverlapsGroupFootprint(GroupMoveMember owner)
    {
        if (owner == null || owner.root == null || grid == null) return false;
        StationInteractionTiles tile = owner.root.GetComponent<StationInteractionTiles>();
        if (tile == null) return false;

        List<Vector3> positions = tile.GetInteractionPositionsFromModel();
        foreach (Vector3 position in positions)
        {
            if (!grid.WorldToCell(position, out int x, out int y)) continue;
            foreach (GroupMoveMember other in groupMoveMembers)
            {
                if (other == owner || other.root == null) continue;
                GetPlacedFootprint(other.root, other.footprint, out int ox, out int oy,
                    out int sx, out int sy, out _);
                if (ox >= 0 && x >= ox && x < ox + sx && y >= oy && y < oy + sy)
                    return true;
            }
        }
        return false;
    }

    void CancelGroupMove()
    {
        foreach (GroupMoveMember member in groupMoveMembers)
        {
            if (member.root == null) continue;
            member.root.transform.SetPositionAndRotation(member.originalPosition, member.originalRotation);
            SetPlacementPreviewValidity(member.root, true);
            ReleasePlacementPreviewTint(member.root);
            grid.SetOccupied(member.originalX, member.originalY, member.sizeX, member.sizeY, true);
            grid.ReserveInteractionHighlightForPlacement(
                member.root.GetComponent<StationInteractionTiles>());
        }
        Physics.SyncTransforms();
        groupMoveMembers.Clear();
        SetHint(IsPlacing);
        actionBar?.Refresh();
    }

    public void ClearStationSelection()
    {
        foreach (GameObject root in selectedObjects)
            if (root != null) root.GetComponent<StationSelectionHighlight>()?.SetSelected(false);
        selectedObjects.Clear();
        actionBar?.Refresh();
    }

    void ShowStationActionMessage(string message)
    {
        actionBar?.ShowMessage(message);
        postTutorialActionMenu?.ShowMessage(message);
    }

    public void RemoveSelectedStations()
    {
        bool tutorialRemoval = OnboardingTutorial.BlocksProgression;
        if (tutorialRemoval && (selectedObjects.Count != 1
            || !OnboardingTutorial.CanRemoveTutorialPurchasedPantry(selectedObjects[0]))) return;
        if (IsStationEditingLocked || IsDragging || IsPlacing || selectedObjects.Count == 0) return;
        if (selectedObjects.Exists(OnboardingTutorial.IsPracticePantryBeingConfigured))
        {
            ShowStationActionMessage("Set the practice Pantry to Potatoes first");
            return;
        }
        if (HasFixedDoorSelected)
        {
            ShowStationActionMessage("The entrance door cannot be removed");
            return;
        }

        PurchaseUndoManager undo = PurchaseUndoManager.Ensure();
        if (undo == null)
        {
            ShowStationActionMessage("Unable to remove this station");
            return;
        }

        int removed = 0;
        int totalRefund = 0;
        bool counterHasMountedStations = false;
        for (int i = selectedObjects.Count - 1; i >= 0; i--)
        {
            GameObject root = selectedObjects[i];
            if (root == null) { selectedObjects.RemoveAt(i); continue; }
            if (tutorialRemoval && !OnboardingTutorial.CanRemoveTutorialPurchasedPantry(root)) continue;
            if (!undo.TryDeletePlacedStation(root, out int refund))
            {
                counterHasMountedStations |= PurchaseUndoManager.HasMountedStations(root);
                continue;
            }
            totalRefund += refund;
            OnboardingTutorial.NotifyTutorialPantryRemoved(root);
            root.GetComponent<StationSelectionHighlight>()?.SetSelected(false);
            selectedObjects.RemoveAt(i);
            removed++;
        }

        if (removed == 0 && counterHasMountedStations)
            ShowStationActionMessage("Delete mounted stations before deleting their counter");
        else if (removed == 0)
            ShowStationActionMessage("Unable to remove this station");
        if (removed > 0)
        {
            Sfx.Play(SfxId.BuildPlace);
            string result = "Deleted " + removed + (removed == 1 ? " station" : " stations")
                + ". 50% base-price refund: $" + totalRefund + ".";
            if (counterHasMountedStations)
                result += " Delete mounted stations before deleting their counter.";
            ShowStationActionMessage(result);
        }
        actionBar?.Refresh();
    }

    public void StoreSelectedStations()
    {
        if (OnboardingTutorial.BlocksProgression || IsStationEditingLocked
            || IsDragging || IsPlacing || selectedObjects.Count == 0 || HasFixedDoorSelected)
            return;

        PurchaseUndoManager undo = PurchaseUndoManager.Ensure();
        if (undo == null)
        {
            ShowStationActionMessage("Unable to store this station");
            return;
        }

        int stored = 0;
        bool counterHasMountedStations = false;
        for (int i = selectedObjects.Count - 1; i >= 0; i--)
        {
            GameObject root = selectedObjects[i];
            if (root == null) { selectedObjects.RemoveAt(i); continue; }
            if (!undo.TryStorePlacedStation(root))
            {
                counterHasMountedStations |= PurchaseUndoManager.HasMountedStations(root);
                continue;
            }
            root.GetComponent<StationSelectionHighlight>()?.SetSelected(false);
            selectedObjects.RemoveAt(i);
            stored++;
        }

        if (stored == 0 && counterHasMountedStations)
            ShowStationActionMessage("Store mounted stations before storing their counter");
        else if (stored == 0)
            ShowStationActionMessage("Unable to store this station");
        else
        {
            Sfx.Play(SfxId.BuildPlace);
            string result = "Stored " + stored + (stored == 1 ? " station" : " stations")
                + ". Available to place again without repurchasing.";
            if (counterHasMountedStations)
                result += " Store mounted stations before storing their counter.";
            ShowStationActionMessage(result);
        }
        actionBar?.Refresh();
    }

    void RemoveFromSelection(GameObject root)
    {
        if (root == null) return;
        selectedObjects.Remove(root);
        root.GetComponent<StationSelectionHighlight>()?.SetSelected(false);
        actionBar?.Refresh();
    }

    void CleanupSelection()
    {
        selectedObjects.RemoveAll(root => root == null);
    }

    void RefreshSelectionHighlights()
    {
        CleanupSelection();
        foreach (GameObject root in selectedObjects)
            StationSelectionHighlight.EnsureOn(root)?.SetSelected(true);
        actionBar?.Refresh();
    }

    void TryStartDrag()
    {
        if (IsStationEditingLocked) return;
        if (Camera.main == null) return;

        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
        int layerMask = placeableLayer.value != 0 ? placeableLayer.value : -1;
        RaycastHit[] hits = Physics.RaycastAll(ray, 500f, layerMask);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (var hit in hits)
        {
            CustomerWallDoor wallDoor = hit.collider.GetComponentInParent<CustomerWallDoor>();
            if (wallDoor != null)
            {
                Sfx.Play(SfxId.UiError);
                return;
            }

            var mounted = hit.collider.GetComponentInParent<CounterMountedItem>();
            if (mounted != null)
            {
                if (!IsDoubleClickEdit(mounted.gameObject)) return;
                Register activeRegister = mounted.GetComponent<Register>();
                if (activeRegister != null && activeRegister.QueueCount + activeRegister.PickupCount > 0)
                {
                    Sfx.Play(SfxId.UiError);
                    return;
                }
                draggingObject = mounted.gameObject;
                draggingMountedItem = mounted;
                dragOriginalSurface = mounted.surface;
                dragOriginalSlot = mounted.slotIndex;
                dragOriginalPosition = draggingObject.transform.position;
                dragOriginalWorldRotation = draggingObject.transform.rotation;
                float authoredY = mounted.itemDefinition != null ? mounted.itemDefinition.placementEuler.y : 0f;
                float surfaceY = dragOriginalSurface != null ? dragOriginalSurface.transform.eulerAngles.y : 0f;
                float relativeY = Mathf.DeltaAngle(surfaceY + authoredY, draggingObject.transform.eulerAngles.y);
                dragRotation = (Mathf.RoundToInt(relativeY / 90f) % 4 + 4) % 4;
                if (IsRotationLocked(mounted.itemDefinition, draggingObject))
                    dragRotation = 0;
                if (dragOriginalSurface != null)
                    dragOriginalSurface.Release(mounted);
                draggingObject.transform.SetParent(null, true);
                SetDraggedObjectHighlighted(draggingObject);
                SetHint(true, true);
                Sfx.Play(SfxId.BuildPickup);
                return;
            }

            var fp = hit.collider.GetComponentInParent<BuildFootprint>();
            if (fp == null) continue;

            GameObject root = fp.gameObject;
            if (root == ghost) continue;
            fp.EnsureMatchesPlacedItem();
            CounterSurface occupiedCounter = root.GetComponent<CounterSurface>();
            if (occupiedCounter != null && !occupiedCounter.IsAvailable)
            {
                Sfx.Play(SfxId.UiError);
                return;
            }

            // Compute effective size from rotation first (needed for origin)

            // Derive rotation from current object (nearest 90�)
            float ay = root.transform.eulerAngles.y;
            int rot = (Mathf.RoundToInt(ay / 90f) % 4 + 4) % 4;
            int sizeX = Mathf.Max(1, fp.sizeX);
            int sizeY = Mathf.Max(1, fp.sizeY);
            if (rot == 1 || rot == 3) { int t = sizeX; sizeX = sizeY; sizeY = t; }

            if (!GetFootprintOriginFromCenter(root.transform.position, sizeX, sizeY, out int ox, out int oy))
                continue;

            if (!IsDoubleClickEdit(root)) return;

            grid.SetOccupied(ox, oy, sizeX, sizeY, false);
            draggingObject = root;
            dragFootprint = fp;
            SetDraggedObjectHighlighted(root);
            dragOrigX = ox;
            dragOrigY = oy;
            dragRotation = rot;
            dragOrigRotation = rot;
            SetHint(true, true);
            Sfx.Play(SfxId.BuildPickup);
            return;
        }
    }

    bool IsDoubleClickEdit(GameObject target)
    {
        if (target == null) return false;
        int id = target.GetInstanceID();
        float now = Time.unscaledTime;
        bool doubled = id == lastEditClickId && now - lastEditClickTime <= EditDoubleClickSeconds;
        lastEditClickId = doubled ? 0 : id;
        lastEditClickTime = now;
        return doubled;
    }

    void TryPlaceDraggedAt(int x, int y)
    {
        if (draggingObject == null || dragFootprint == null) return;

        GetEffectiveDragSize(out int sizeX, out int sizeY);
        Vector3 pos = grid.GetFootprintCenter(x, y, sizeX, sizeY);
        pos.y = GetYOnFloor(draggingObject, grid.Origin.y);
        if (!grid.CanPlaceWithInteractionHighlight(x, y, sizeX, sizeY,
            draggingObject.GetComponent<StationInteractionTiles>(), pos,
            draggingObject.transform.rotation))
        {
            Sfx.Play(SfxId.BuildPlaceFail);
            return;
        }

        draggingObject.transform.position = pos;
        grid.SetOccupied(x, y, sizeX, sizeY, true);
        Sfx.Play(SfxId.BuildPlace);
        EndDrag();
    }

    void TryPlaceDraggedGroundPickupStation(CounterSurface surface, int slot)
    {
        if (draggingObject == null || draggingGroundPickupStation == null || surface == null)
            return;
        if (!surface.OpenGroundStationSlot(slot))
        {
            Sfx.Play(SfxId.BuildPlaceFail);
            return;
        }

        ItemDefinition item = draggingGroundPickupStation.GetItemDefinition();
        Vector3 position = surface.GetSlotWorldCenter(slot);
        position.y = GetYOnFloor(draggingObject, grid != null ? grid.Origin.y : position.y);
        draggingObject.transform.position = position;
        draggingGroundPickupStation.BindSlot(surface, slot, item);

        GetPlacedFootprint(draggingObject, dragFootprint,
            out int x, out int y, out int sizeX, out int sizeY, out _);
        if (grid != null)
        {
            if (x >= 0 && y >= 0) grid.SetOccupied(x, y, sizeX, sizeY, true);
            else grid.ResyncOccupancyFromScene();
        }
        Sfx.Play(SfxId.BuildPlace);
        EndDrag();
    }

    void TryPlaceDraggedOnCounter(CounterSurface surface, int slot)
    {
        if (draggingObject == null || draggingMountedItem == null || surface == null || !surface.IsAvailable)
            return;
        PositionOnCounter(draggingObject, draggingMountedItem.itemDefinition, surface, slot, dragRotation);
        if (!surface.Attach(draggingMountedItem, slot)) return;
        RememberCounterPlacement(draggingMountedItem.itemDefinition, slot, dragRotation);
        FinalizeMountedOrientation(draggingObject);
        Sfx.Play(SfxId.BuildPlace);
        EndDrag();
    }

    public void CancelDrag()
    {
        if (groupMoveMembers.Count > 0)
        {
            CancelGroupMove();
            return;
        }
        if (draggingObject == null) return;

        if (draggingWallDoor != null)
        {
            draggingObject.transform.SetPositionAndRotation(dragOriginalPosition, dragOriginalWorldRotation);
            draggingWallDoor.wallSide = dragOriginalWallSide;
            RefreshPerimeterWalls();
            EndDrag();
            return;
        }

        if (draggingMountedItem != null)
        {
            draggingObject.transform.position = dragOriginalPosition;
            draggingObject.transform.rotation = dragOriginalWorldRotation;
            if (dragOriginalSurface != null)
                dragOriginalSurface.Attach(draggingMountedItem, dragOriginalSlot);
            EndDrag();
            return;
        }

        if (draggingGroundPickupStation != null)
        {
            draggingObject.transform.SetPositionAndRotation(dragOriginalPosition, dragOriginalWorldRotation);
            if (dragOriginalGroundPickupSurface != null
                && dragOriginalGroundPickupSurface.OpenGroundStationSlot(dragOriginalGroundPickupSlot))
                draggingGroundPickupStation.BindSlot(
                    dragOriginalGroundPickupSurface, dragOriginalGroundPickupSlot,
                    draggingGroundPickupStation.GetItemDefinition());
            if (dragOrigX >= 0 && dragOrigY >= 0)
                grid.SetOccupied(dragOrigX, dragOrigY,
                    Mathf.Max(1, dragFootprint.sizeX), Mathf.Max(1, dragFootprint.sizeY), true);
            else if (grid != null)
                grid.ResyncOccupancyFromScene();
            EndDrag();
            return;
        }

        if (dragFootprint == null) return;

        draggingObject.transform.rotation = Quaternion.Euler(0f, dragOrigRotation * 90f, 0f);
        int sizeX = Mathf.Max(1, dragFootprint.sizeX);
        int sizeY = Mathf.Max(1, dragFootprint.sizeY);
        if (dragOrigRotation == 1 || dragOrigRotation == 3) { int t = sizeX; sizeX = sizeY; sizeY = t; }
        Vector3 pos = grid.GetFootprintCenter(dragOrigX, dragOrigY, sizeX, sizeY);
        pos.y = GetYOnFloor(draggingObject, grid.Origin.y);
        draggingObject.transform.position = pos;
        grid.SetOccupied(dragOrigX, dragOrigY, sizeX, sizeY, true);
        EndDrag();
    }

    void EndDrag()
    {
        GameObject movedObject = draggingObject;
        SetPreviewVisible(movedObject, true);
        SetPlacementPreviewValidity(movedObject, true);
        ReleasePlacementPreviewTint(movedObject);
        bool moved = movedObject != null
            && (Vector3.Distance(movedObject.transform.position, dragOriginalPosition) > 0.05f
                || Quaternion.Angle(movedObject.transform.rotation, dragOriginalWorldRotation) > 1f);
        if (moved && movedObject.GetComponent<StationNode>() != null)
            TutorialVoiceEvents.Raise(TutorialVoiceEventId.StationRepositioned, movedObject);

        if (grid != null && movedObject != null)
            grid.ReserveInteractionHighlightForPlacement(
                movedObject.GetComponent<StationInteractionTiles>());

        // Flush moved station colliders immediately. Shifts can be paused in
        // Plan/Build mode, where waiting for the next physics tick is unreliable.
        Physics.SyncTransforms();

        if (draggingWallDoor != null)
            draggingWallDoor.GetComponent<CameraOcclusionWall>()?.SetPlacementLock(false);
        ClearDraggedObjectHighlight();
        draggingObject = null;
        dragFootprint = null;
        draggingMountedItem = null;
        draggingGroundPickupStation = null;
        draggingWallDoor = null;
        dragOriginalSurface = null;
        dragOriginalSlot = -1;
        dragOriginalGroundPickupSurface = null;
        dragOriginalGroundPickupSlot = -1;
        SetHint(IsPlacing);
        RefreshSelectionHighlights();
    }

    void ApplyDraggedRotation()
    {
        if (draggingObject == null) return;
        if (draggingMountedItem != null)
        {
            ItemDefinition item = draggingMountedItem.itemDefinition;
            Quaternion baseRotation = dragOriginalSurface != null ? dragOriginalSurface.transform.rotation : Quaternion.identity;
            Vector3 authored = item != null ? item.placementEuler : Vector3.zero;
            draggingObject.transform.rotation = baseRotation * Quaternion.Euler(authored + Vector3.up * (dragRotation * 90f));
            return;
        }
        draggingObject.transform.rotation = Quaternion.Euler(0f, dragRotation * 90f, 0f);
    }

    void SetDraggedObjectHighlighted(GameObject selectedObject)
    {
        dragSelectionHighlight = StationSelectionHighlight.EnsureOn(selectedObject);
        if (dragSelectionHighlight != null)
            dragSelectionHighlight.SetSelected(true);
    }

    void ClearDraggedObjectHighlight()
    {
        if (dragSelectionHighlight != null && !selectedObjects.Contains(dragSelectionHighlight.gameObject))
            dragSelectionHighlight.SetSelected(false);
        dragSelectionHighlight = null;
    }

    void TryPlaceAt(int x, int y)
    {
        if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress) return;
        if (placingItem == null) return;

        // Require either owned inventory or an affordable purchase awaiting placement.
        if (inventory.GetCount(placingItem) <= 0 && !pendingPurchaseForPlacement)
        {
            CancelPlacement();
            return;
        }

        GetEffectivePlacementSize(out int sizeX, out int sizeY);

        // Check space
        Vector3 candidatePosition = grid.GetFootprintCenter(x, y, sizeX, sizeY);
        candidatePosition.y = GetYOnFloor(ghost, grid.Origin.y);
        Quaternion candidateRotation = ghost != null
            ? ghost.transform.rotation
            : Quaternion.Euler(placingItem.placementEuler + Vector3.up * (placementRotation * 90f));
        if (!grid.CanPlaceWithInteractionHighlight(x, y, sizeX, sizeY,
            ghost != null ? ghost.GetComponent<StationInteractionTiles>() : null,
            candidatePosition, candidateRotation))
        {
            Sfx.Play(SfxId.BuildPlaceFail);
            return;
        }

        // Consume inventory
        if (!TryConsumePlacementItem())
        {
            return;
        }

        // Place real object (centered on footprint, bottom on floor, with placement rotation)
        var placed = Instantiate(placingItem.prefab);
        placed.transform.localScale = GetPlacementScale(placingItem);
        placed.transform.rotation = Quaternion.Euler(placingItem.placementEuler + Vector3.up * (placementRotation * 90f));
        ConfigurePlacedObject(placed, placingItem);
        ApplyRecommendedStationSetup(placed, placingItem);
        Vector3 pos = grid.GetFootprintCenter(x, y, sizeX, sizeY);
        placed.transform.position = pos;
        pos.y = GetYOnFloor(placed, grid.Origin.y);
        placed.transform.position = pos;
        var pbi = placed.GetComponent<PlacedBuildItem>();
        if (pbi == null) pbi = placed.AddComponent<PlacedBuildItem>();
        pbi.itemDefinition = placingItem;

        // Refresh inventory UI so quantities update
        var invUI = FindObjectOfType<InventoryUI>();
        if (invUI) invUI.RefreshAll();

        // Mark occupied + not walkable
        grid.SetOccupied(x, y, sizeX, sizeY, true);
        grid.ReserveInteractionHighlightForPlacement(
            placed.GetComponent<StationInteractionTiles>());
        Sfx.Play(SfxId.BuildPlace);

        var undo = PurchaseUndoManager.Ensure();
        if (undo != null)
            undo.NotifyStationPlaced(placingItem, placed);

        ConnectRecommendedStationFlow(placed);

        FinishPlacementIfNeeded();
    }

    void TryPlaceCustomerDoor(Vector3 position, Quaternion rotation, CustomerWallDoor.WallSide side)
    {
        if (placingItem == null || placingItem.placementSurface != ItemDefinition.PlacementSurface.CustomerWall)
            return;
        CustomerWallDoor previewDoor = ghost != null ? ghost.GetComponent<CustomerWallDoor>() : null;
        if (inventory.GetCount(placingItem) <= 0 && !pendingPurchaseForPlacement)
        {
            CancelPlacement();
            return;
        }
        if (!IsDoorLocationAvailable(side, position, previewDoor))
        {
            Sfx.Play(SfxId.BuildPlaceFail);
            return;
        }
        if (!TryConsumePlacementItem())
        {
            return;
        }

        GameObject placed = Instantiate(placingItem.prefab);
        placed.transform.localScale = GetPlacementScale(placingItem);
        placed.transform.SetPositionAndRotation(position, rotation);
        CustomerWallDoor door = placed.GetComponent<CustomerWallDoor>();
        if (door == null) door = placed.AddComponent<CustomerWallDoor>();
        door.wallSide = side;
        door.EnsureWallCutaway();

        PlacedBuildItem pbi = placed.GetComponent<PlacedBuildItem>();
        if (pbi == null) pbi = placed.AddComponent<PlacedBuildItem>();
        pbi.itemDefinition = placingItem;

        InventoryUI invUI = FindObjectOfType<InventoryUI>();
        if (invUI != null) invUI.RefreshAll();
        RefreshPerimeterWalls();
        Sfx.Play(SfxId.BuildPlace);

        PurchaseUndoManager undo = PurchaseUndoManager.Ensure();
        if (undo != null) undo.NotifyStationPlaced(placingItem, placed);
        FinishPlacementIfNeeded();
    }

    void TryPlaceDraggedDoor(Vector3 position, Quaternion rotation, CustomerWallDoor.WallSide side)
    {
        if (draggingObject == null || draggingWallDoor == null) return;
        if (!IsDoorLocationAvailable(side, position, draggingWallDoor))
        {
            Sfx.Play(SfxId.BuildPlaceFail);
            return;
        }

        draggingObject.transform.SetPositionAndRotation(position, rotation);
        draggingWallDoor.wallSide = side;
        draggingWallDoor.EnsureWallCutaway();
        RefreshPerimeterWalls();
        Sfx.Play(SfxId.BuildPlace);
        EndDrag();
    }

    bool TryGetCustomerWallPlacement(GameObject preview, out Vector3 position,
        out Quaternion rotation, out CustomerWallDoor.WallSide side)
    {
        position = Vector3.zero;
        rotation = Quaternion.identity;
        side = CustomerWallDoor.WallSide.South;
        if (!TryGetCustomerDoorTile(out Vector3 tileCenter, out float floorY,
            out Vector3 wallPosition, out side)) return false;

        float yaw = side == CustomerWallDoor.WallSide.East
            ? 90f
            : side == CustomerWallDoor.WallSide.North ? 180f : 0f;

        ItemDefinition doorDefinition = placingItem;
        if (doorDefinition == null && preview != null)
        {
            PlacedBuildItem placedItem = preview.GetComponent<PlacedBuildItem>();
            if (placedItem != null) doorDefinition = placedItem.itemDefinition;
        }
        Quaternion candidateRotation = Quaternion.Euler(doorDefinition != null
            ? doorDefinition.placementEuler + Vector3.up * yaw
            : Vector3.up * yaw);
        Vector3 candidatePosition = wallPosition;

        if (preview != null)
        {
            preview.transform.rotation = candidateRotation;
            preview.transform.position = candidatePosition;
            candidatePosition = AlignDoorModelToWall(preview, candidatePosition, floorY, side);
            preview.transform.position = candidatePosition;
            CustomerWallDoor previewDoor = preview.GetComponent<CustomerWallDoor>();
            if (previewDoor != null)
            {
                previewDoor.wallSide = side;
                RequestDoorPreviewWallRefresh(candidatePosition, side);
            }
        }

        CustomerWallDoor ignored = draggingWallDoor != null
            ? draggingWallDoor
            : preview != null ? preview.GetComponent<CustomerWallDoor>() : null;
        if (!IsDoorLocationAvailable(side, candidatePosition, ignored)) return false;
        position = candidatePosition;
        rotation = candidateRotation;
        return true;
    }

    void RequestDoorPreviewWallRefresh(Vector3 position, CustomerWallDoor.WallSide side)
    {
        bool changed = !hasDoorPreviewWallLocation
            || side != lastDoorPreviewWallSide
            || (position - lastDoorPreviewWallPosition).sqrMagnitude > 0.0001f;
        if (!changed) return;

        hasDoorPreviewWallLocation = true;
        lastDoorPreviewWallPosition = position;
        lastDoorPreviewWallSide = side;
        KitchenPerimeterWalls walls = FindFirstObjectByType<KitchenPerimeterWalls>();
        if (walls != null) walls.RequestRefresh();
    }

    static Vector3 AlignDoorModelToWall(GameObject doorObject, Vector3 wallBoundary,
        float floorY, CustomerWallDoor.WallSide side)
    {
        if (doorObject == null) return wallBoundary;

        KitchenPerimeterWalls walls = FindFirstObjectByType<KitchenPerimeterWalls>();
        float halfThickness = walls != null ? Mathf.Max(0.05f, walls.thickness * 0.5f) : 0.5f;
        float inset = walls != null ? walls.wallInset : 0f;
        float outwardOffset = Mathf.Max(0f, halfThickness - inset);

        Bounds bounds = GetCombinedBounds(doorObject);
        Vector3 correction = Vector3.zero;
        correction.y = floorY - bounds.min.y;

        if (side == CustomerWallDoor.WallSide.East)
        {
            float wallCenterX = wallBoundary.x + outwardOffset;
            correction.x = wallCenterX - bounds.center.x;
            correction.z = wallBoundary.z - bounds.center.z;
        }
        else
        {
            float direction = side == CustomerWallDoor.WallSide.North ? 1f : -1f;
            float wallCenterZ = wallBoundary.z + direction * outwardOffset;
            correction.x = wallBoundary.x - bounds.center.x;
            correction.z = wallCenterZ - bounds.center.z;
        }

        return doorObject.transform.position + correction;
    }

    public bool TryGetCustomerDoorHighlight(out Vector3 tileCenter, out float tileSize)
    {
        tileCenter = Vector3.zero;
        tileSize = grid != null ? Mathf.Max(0.1f, grid.cellSize) : 1f;
        if (!IsCustomerWallPlacementActive) return false;
        return TryGetCustomerDoorTile(out tileCenter, out _, out _, out _);
    }

    bool TryGetCustomerDoorTile(out Vector3 tileCenter, out float floorY,
        out Vector3 wallPosition, out CustomerWallDoor.WallSide side)
    {
        tileCenter = Vector3.zero;
        floorY = 0f;
        wallPosition = Vector3.zero;
        side = CustomerWallDoor.WallSide.South;
        if (Camera.main == null || grid == null) return false;

        Transform customer = grid.customerFloor;
        if (customer == null)
        {
            GameObject found = GameObject.Find("CustomerFloor");
            if (found != null) customer = found.transform;
        }
        Renderer customerRenderer = customer != null ? customer.GetComponentInChildren<Renderer>() : null;
        if (customerRenderer == null) return false;

        float minX = customerRenderer.bounds.min.x;
        float maxX = customerRenderer.bounds.max.x;
        float minZ = customerRenderer.bounds.min.z;
        float maxZ = customerRenderer.bounds.max.z;
        KitchenPerimeterWalls walls = FindFirstObjectByType<KitchenPerimeterWalls>();
        if (walls != null && walls.TryGetLobbyWallBounds(out float wallMinX, out float wallMaxX,
            out float wallMinZ, out float wallMaxZ))
        {
            minX = wallMinX;
            maxX = wallMaxX;
            minZ = wallMinZ;
            maxZ = wallMaxZ;
        }
        floorY = customerRenderer.bounds.max.y;

        float cell = Mathf.Max(0.1f, grid.cellSize);
        float originX = grid.Origin.x
            + Mathf.Round((minX - grid.Origin.x) / cell) * cell;
        float originZ = grid.Origin.z
            + Mathf.Round((minZ - grid.Origin.z) / cell) * cell;
        int width = Mathf.Max(1, Mathf.RoundToInt((maxX - minX) / cell));
        int height = Mathf.Max(1, Mathf.RoundToInt((maxZ - minZ) / cell));
        maxX = originX + width * cell;
        maxZ = originZ + height * cell;

        if (!TryGetDoorAimPoint(floorY, out Vector3 aim))
            return false;

        float distSouth = Mathf.Abs(aim.z - originZ);
        float distEast = Mathf.Abs(aim.x - maxX);
        float distNorth = Mathf.Abs(aim.z - maxZ);
        float nearest = Mathf.Min(distSouth, Mathf.Min(distEast, distNorth));
        float snapRange = cell * 6f;
        if (nearest > snapRange)
            return false;

        if (distEast <= distSouth && distEast <= distNorth)
            side = CustomerWallDoor.WallSide.East;
        else if (distSouth <= distNorth)
            side = CustomerWallDoor.WallSide.South;
        else
            side = CustomerWallDoor.WallSide.North;

        // Keep the wide door frame off the corners.
        float cornerPad = cell * 1.5f;
        float alongMin;
        float alongMax;
        float along;
        if (side == CustomerWallDoor.WallSide.East)
        {
            alongMin = originZ + cornerPad;
            alongMax = maxZ - cornerPad;
            along = Mathf.Clamp(aim.z, alongMin, alongMax);
            int z = Mathf.Clamp(Mathf.FloorToInt((along - originZ) / cell), 1, height - 2);
            tileCenter = new Vector3(maxX - cell * 0.5f, floorY + 0.04f, originZ + (z + 0.5f) * cell);
            wallPosition = new Vector3(maxX, floorY, tileCenter.z);
        }
        else
        {
            alongMin = originX + cornerPad;
            alongMax = maxX - cornerPad;
            along = Mathf.Clamp(aim.x, alongMin, alongMax);
            int x = Mathf.Clamp(Mathf.FloorToInt((along - originX) / cell), 1, width - 2);
            float wallZ = side == CustomerWallDoor.WallSide.South ? originZ : maxZ;
            tileCenter = new Vector3(originX + (x + 0.5f) * cell, floorY + 0.04f, wallZ);
            wallPosition = new Vector3(tileCenter.x, floorY, wallZ);
        }

        return alongMax > alongMin;
    }

    bool TryGetDoorAimPoint(float floorY, out Vector3 aim)
    {
        aim = Vector3.zero;
        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);

        RaycastHit[] hits = Physics.RaycastAll(ray, 500f);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i].collider;
            if (col == null) continue;
            if (ghost != null && col.transform.IsChildOf(ghost.transform)) continue;
            if (draggingObject != null && col.transform.IsChildOf(draggingObject.transform))
            {
                aim = hits[i].point;
                return true;
            }
            aim = hits[i].point;
            return true;
        }

        Plane floorPlane = new Plane(Vector3.up, new Vector3(0f, floorY, 0f));
        if (!floorPlane.Raycast(ray, out float rayDistance) || rayDistance < 0f)
            return false;
        aim = ray.GetPoint(rayDistance);
        return true;
    }

    bool IsDoorLocationAvailable(CustomerWallDoor.WallSide side, Vector3 position, CustomerWallDoor ignored)
    {
        CustomerWallDoor[] doors = FindObjectsByType<CustomerWallDoor>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        float minimumSpacing = Mathf.Max(1.75f, grid != null ? grid.cellSize * 1.75f : 1.75f);
        foreach (CustomerWallDoor door in doors)
        {
            if (door == null || door == ignored || door.wallSide != side) continue;
            float distance = side == CustomerWallDoor.WallSide.East
                ? Mathf.Abs(door.transform.position.z - position.z)
                : Mathf.Abs(door.transform.position.x - position.x);
            if (distance < minimumSpacing) return false;
        }
        return true;
    }

    void RefreshPerimeterWalls()
    {
        KitchenPerimeterWalls walls = FindFirstObjectByType<KitchenPerimeterWalls>();
        if (walls != null) walls.FitToGrid();
    }

    public void EnsureCustomerEntrance()
    {
        EnsureRequiredCustomerDoors();
    }

    void EnsureRequiredCustomerDoors()
    {
        CustomerWallDoor entrance = null;
        CustomerWallDoor[] existing = FindObjectsByType<CustomerWallDoor>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < existing.Length; i++)
        {
            CustomerWallDoor door = existing[i];
            if (door == null) continue;
            if (door.name.IndexOf("Ghost", System.StringComparison.OrdinalIgnoreCase) >= 0)
                continue;
            if (door.GetComponentInParent<Canvas>() != null) continue;
            if (door.role != CustomerWallDoor.DoorRole.Entrance) continue;
            if (!door.gameObject.activeInHierarchy)
            {
                if (entrance == null)
                    door.gameObject.SetActive(true);
                else
                    continue;
            }
            bool duplicate = door.name.IndexOf("(Clone)", System.StringComparison.Ordinal) >= 0;
            bool keptDuplicate = entrance != null
                && entrance.name.IndexOf("(Clone)", System.StringComparison.Ordinal) >= 0;
            if (entrance == null
                || (door.permanentFixture && !entrance.permanentFixture)
                || (!duplicate && keptDuplicate))
                entrance = door;
        }

        ItemDefinition definition = FindCustomerDoorDefinition();
        if (entrance == null)
        {
            if (definition == null || definition.prefab == null)
            {
                ScheduleCustomerEntranceRetry();
                return;
            }
            entrance = CreateRequiredCustomerDoor(definition, CustomerWallDoor.DoorRole.Entrance,
                CustomerWallDoor.WallSide.East, 0.36f);
            if (entrance == null)
            {
                ScheduleCustomerEntranceRetry();
                return;
            }
        }
        CancelInvoke(nameof(EnsureRequiredCustomerDoors));
        if (definition != null)
            ConfigureRequiredDoor(entrance, definition, CustomerWallDoor.DoorRole.Entrance);
        for (int i = 0; i < existing.Length; i++)
        {
            CustomerWallDoor door = existing[i];
            if (!CustomerWallDoor.IsGameplayDoor(door) || door == entrance) continue;
            Destroy(door.gameObject);
        }
        RefreshPerimeterWalls();
        CancelInvoke(nameof(RefreshPerimeterWalls));
        Invoke(nameof(RefreshPerimeterWalls), 0.05f);
    }

    void ScheduleCustomerEntranceRetry()
    {
        if (!IsInvoking(nameof(EnsureRequiredCustomerDoors)))
            Invoke(nameof(EnsureRequiredCustomerDoors), 0.5f);
    }

    ItemDefinition FindCustomerDoorDefinition()
    {
        if (inventory == null)
            inventory = FindFirstObjectByType<InventoryManager>();
        if (inventory == null || inventory.allItems == null) return null;
        for (int i = 0; i < inventory.allItems.Count; i++)
        {
            ItemDefinition item = inventory.allItems[i];
            if (item != null
                && item.prefab != null
                && item.placementSurface == ItemDefinition.PlacementSurface.CustomerWall)
                return item;
        }
        return null;
    }

    CustomerWallDoor CreateRequiredCustomerDoor(ItemDefinition definition,
        CustomerWallDoor.DoorRole role, CustomerWallDoor.WallSide side, float along01)
    {
        if (!TryGetDefaultDoorBoundary(side, along01, out Vector3 boundary, out float floorY))
            return null;

        GameObject placed = Instantiate(definition.prefab);
        placed.name = role == CustomerWallDoor.DoorRole.Entrance
            ? "Customer Entrance"
            : "Customer Exit";
        placed.transform.localScale = GetPlacementScale(definition);
        float yaw = side == CustomerWallDoor.WallSide.East
            ? 90f
            : side == CustomerWallDoor.WallSide.North ? 180f : 0f;
        placed.transform.rotation = Quaternion.Euler(definition.placementEuler + Vector3.up * yaw);
        placed.transform.position = boundary;
        placed.transform.position = AlignDoorModelToWall(placed, boundary, floorY, side);

        CustomerWallDoor door = placed.GetComponent<CustomerWallDoor>();
        if (door == null) door = placed.AddComponent<CustomerWallDoor>();
        door.wallSide = side;
        door.role = role;
        door.permanentFixture = true;

        PlacedBuildItem placedItem = placed.GetComponent<PlacedBuildItem>();
        if (placedItem == null) placedItem = placed.AddComponent<PlacedBuildItem>();
        placedItem.itemDefinition = definition;
        door.EnsureWallCutaway();
        return door;
    }

    static void ConfigureRequiredDoor(CustomerWallDoor door, ItemDefinition definition,
        CustomerWallDoor.DoorRole role)
    {
        if (door == null) return;
        door.role = role;
        door.permanentFixture = true;
        door.gameObject.name = role == CustomerWallDoor.DoorRole.Entrance
            ? "Customer Entrance"
            : "Customer Exit";
        PlacedBuildItem placedItem = door.GetComponent<PlacedBuildItem>();
        if (placedItem == null) placedItem = door.gameObject.AddComponent<PlacedBuildItem>();
        if (placedItem.itemDefinition == null) placedItem.itemDefinition = definition;
        door.EnsureWallCutaway();
    }

    bool TryGetDefaultDoorBoundary(CustomerWallDoor.WallSide side, float along01,
        out Vector3 boundary, out float floorY)
    {
        boundary = Vector3.zero;
        floorY = 0f;
        Transform customer = grid != null ? grid.customerFloor : null;
        if (customer == null)
        {
            GameObject found = GameObject.Find("CustomerFloor");
            if (found != null) customer = found.transform;
        }
        Renderer floorRenderer = customer != null ? customer.GetComponentInChildren<Renderer>() : null;
        if (floorRenderer == null) return false;

        Bounds floorBounds = floorRenderer.bounds;
        float minX = floorBounds.min.x;
        float maxX = floorBounds.max.x;
        float minZ = floorBounds.min.z;
        float maxZ = floorBounds.max.z;
        KitchenPerimeterWalls walls = FindFirstObjectByType<KitchenPerimeterWalls>();
        if (walls != null && walls.TryGetLobbyWallBounds(out float wallMinX,
            out float wallMaxX, out float wallMinZ, out float wallMaxZ))
        {
            minX = wallMinX;
            maxX = wallMaxX;
            minZ = wallMinZ;
            maxZ = wallMaxZ;
        }

        floorY = floorBounds.max.y;
        float cell = grid != null ? Mathf.Max(0.1f, grid.cellSize) : 1f;
        float pad = cell * 1.5f;
        along01 = Mathf.Clamp01(along01);
        if (side == CustomerWallDoor.WallSide.East)
        {
            float z = Mathf.Lerp(minZ + pad, maxZ - pad, along01);
            boundary = new Vector3(maxX, floorY, z);
        }
        else
        {
            float x = Mathf.Lerp(minX + pad, maxX - pad, along01);
            float z = side == CustomerWallDoor.WallSide.North ? maxZ : minZ;
            boundary = new Vector3(x, floorY, z);
        }
        return maxX - minX > pad * 2f && maxZ - minZ > pad * 2f;
    }

    void TryPlaceOnCounter(CounterSurface surface, int slot)
    {
        if (placingItem == null || surface == null || !surface.IsAvailable) return;
        if (inventory.GetCount(placingItem) <= 0 && !pendingPurchaseForPlacement)
        {
            CancelPlacement();
            return;
        }
        if (!TryConsumePlacementItem())
        {
            return;
        }

        GameObject placed = Instantiate(placingItem.prefab);
        ConfigurePlacedObject(placed, placingItem);
        ApplyRecommendedStationSetup(placed, placingItem);
        var mounted = placed.GetComponent<CounterMountedItem>();
        if (mounted == null) mounted = placed.AddComponent<CounterMountedItem>();
        mounted.itemDefinition = placingItem;
        PositionOnCounter(placed, placingItem, surface, slot, placementRotation);
        surface.Attach(mounted, slot);
        RememberCounterPlacement(placingItem, slot, placementRotation);
        FinalizeMountedOrientation(placed);
        grid?.ReserveInteractionHighlightForPlacement(
            placed.GetComponent<StationInteractionTiles>());

        var pbi = placed.GetComponent<PlacedBuildItem>();
        if (pbi == null) pbi = placed.AddComponent<PlacedBuildItem>();
        pbi.itemDefinition = placingItem;

        var invUI = FindObjectOfType<InventoryUI>();
        if (invUI != null) invUI.RefreshAll();
        Sfx.Play(SfxId.BuildPlace);

        var undo = PurchaseUndoManager.Ensure();
        if (undo != null) undo.NotifyStationPlaced(placingItem, placed);
        ConnectRecommendedStationFlow(placed);
        FinishPlacementIfNeeded();
    }

    void FinishPlacementIfNeeded()
    {
        if (placingItem != null && (cancelAfterSingleRecommendedPlacement
            || inventory == null || inventory.GetCount(placingItem) <= 0))
            CancelPlacement();
    }

    bool TryConsumePlacementItem()
    {
        if (inventory == null || !inventory.TryConsumeForPlacement(placingItem, out bool purchasedNow))
        {
            Sfx.Play(SfxId.UiError);
            return false;
        }
        if (purchasedNow)
            Sfx.Play(SfxId.Purchase);
        return true;
    }

    /// <summary>
    /// Debug setup helper. Places one missing instance of every station definition
    /// on valid floor cells or free counter slots without charging the player.
    /// </summary>
    public int DebugPlaceAllStations()
    {
        if (grid == null) grid = GridManager.Instance != null
            ? GridManager.Instance
            : FindFirstObjectByType<GridManager>();
        if (inventory == null) inventory = FindFirstObjectByType<InventoryManager>();
        if (grid == null || inventory == null || inventory.allItems == null) return 0;

        CancelPlacement();
        CancelDrag();
        grid.ResyncOccupancyFromScene();
        RememberPlacedRegisterAndPickup();

        int placedCount = 0;
        foreach (ItemDefinition item in inventory.allItems)
        {
            if (!IsDebugStationDefinition(item)) continue;

            int existing = GetDebugStationPlacedCount(item);
            // Register and pickup stay on the slots the player chose.
            // Do not add extra copies on a different part of the counter.
            int desiredCount = IsPlayerAnchoredStation(item)
                ? Mathf.Max(existing, 1)
                : 1;
            int missingCount = Mathf.Max(0, desiredCount - existing);
            for (int copy = 0; copy < missingCount; copy++)
            {
                bool placed = item.placementSurface == ItemDefinition.PlacementSurface.Counter
                    ? DebugPlaceCounterStation(item)
                    : item.placementSurface == ItemDefinition.PlacementSurface.Floor
                        && DebugPlaceFloorStation(item);
                if (!placed) break;
                placedCount++;
            }
        }

        PurchaseUndoManager.Instance?.ClearHistory();
        grid.ResyncOccupancyFromScene();
        inventory.RefreshPlacedStationCounts();
        FindFirstObjectByType<InventoryUI>(FindObjectsInactive.Include)?.RefreshAll();
        FindFirstObjectByType<WorkersUI>(FindObjectsInactive.Include)?.Refresh();
        return placedCount;
    }

    /// <summary>Seeds the small inherited burger line used by onboarding.</summary>
    public bool EnsureTutorialBurgerStations()
    {
        if (grid == null) grid = GridManager.Instance != null
            ? GridManager.Instance : FindFirstObjectByType<GridManager>();
        if (inventory == null) inventory = FindFirstObjectByType<InventoryManager>();
        if (grid == null || inventory == null || inventory.allItems == null) return false;

        CancelPlacement();
        CancelDrag();
        // Hide the old scene registers. The tutorial uses one register from the
        // same build-catalog prefab players can buy later.
        foreach (Register oldRegister in FindObjectsByType<Register>(
            FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (oldRegister != null
                && oldRegister.GetComponentInParent<PlacedBuildItem>() == null)
                oldRegister.gameObject.SetActive(false);
        grid.ResyncOccupancyFromScene();
        RememberPlacedRegisterAndPickup();

        string[] names = { "Freezer", "Pantry", "Grill MK1", "Assembly Station MK1",
            "Pickup Station MK1", "Register" };
        bool ready = true;
        foreach (string name in names)
        {
            ItemDefinition item = null;
            foreach (ItemDefinition candidate in inventory.allItems)
                if (candidate != null && candidate.itemName == name)
                {
                    item = candidate;
                    break;
                }
            if (item == null || item.prefab == null)
            {
                Debug.LogError("Tutorial station definition is missing: " + name);
                ready = false;
                continue;
            }
            if (GetDebugStationPlacedCount(item) > 0) continue;
            bool placed = IsPickupStationDefinition(item)
                ? PlaceTutorialPickupStation(item)
                : item.placementSurface == ItemDefinition.PlacementSurface.Counter
                    ? PlaceTutorialCounterStation(item)
                    : item.placementSurface == ItemDefinition.PlacementSurface.Floor
                        && DebugPlaceFloorStation(item);
            if (!placed)
            {
                Debug.LogError("Tutorial could not place " + name + " in the starter kitchen.");
                ready = false;
            }
        }
        grid.ResyncOccupancyFromScene();
        inventory.RefreshPlacedStationCounts();
        return ready;
    }

    bool PlaceTutorialCounterStation(ItemDefinition item)
    {
        int span = Mathf.Max(1, item.counterSlotSpan);
        CounterSurface bestSurface = null;
        int bestSlot = -1;
        float bestDistance = float.PositiveInfinity;
        foreach (CounterSurface surface in FindObjectsByType<CounterSurface>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (surface.GetComponentInParent<CounterMountedItem>() != null) continue;
            for (int slot = 0; slot <= Mathf.Max(1, surface.slotCount) - span; slot++)
            {
                if (!surface.IsSlotRangeAvailable(slot, span)) continue;
                float distance = Mathf.Abs(surface.GetSlotWorldCenter(slot, span).z - 3.5f);
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                bestSurface = surface;
                bestSlot = slot;
            }
        }
        return bestSurface != null && bestSlot >= 0
            && MountDebugStation(item, bestSurface, bestSlot, 0);
    }

    bool PlaceTutorialPickupStation(ItemDefinition item)
    {
        foreach (CounterSurface surface in FindObjectsByType<CounterSurface>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (surface.GetComponentInParent<CounterMountedItem>() != null) continue;
            for (int slot = 0; slot < Mathf.Max(1, surface.slotCount); slot++)
            {
                if (!surface.IsSlotRangeAvailable(slot, 1)
                    || surface.GetGroundStationAtSlot(slot) != null
                    || !surface.OpenGroundStationSlot(slot)) continue;
                GameObject placed = Instantiate(item.prefab);
                placed.name = item.itemName + " (Tutorial)";
                placed.transform.localScale = GetPlacementScale(item);
                placed.transform.rotation = Quaternion.Euler(item.placementEuler);
                ConfigurePlacedObject(placed, item);
                Vector3 position = surface.GetSlotWorldCenter(slot);
                position.y = GetYOnFloor(placed, grid.Origin.y);
                placed.transform.position = position;
                var marker = placed.GetComponent<PlacedBuildItem>()
                    ?? placed.AddComponent<PlacedBuildItem>();
                marker.itemDefinition = item;
                var groundPlacement = placed.GetComponent<GroundPickupStationPlacement>()
                    ?? placed.AddComponent<GroundPickupStationPlacement>();
                groundPlacement.BindSlot(surface, slot, item);
                return true;
            }
        }
        return false;
    }

    static bool IsDebugStationDefinition(ItemDefinition item)
    {
        if (item == null || item.prefab == null
            || item.placementSurface == ItemDefinition.PlacementSurface.CustomerWall)
            return false;
        GameObject prefab = item.prefab;
        return item.buildFunction == ItemDefinition.BuildFunction.Register
            || prefab.GetComponentInChildren<Register>(true) != null
            || prefab.GetComponentInChildren<FreezerStation>(true) != null
            || prefab.GetComponentInChildren<GrillStation>(true) != null
            || prefab.GetComponentInChildren<FryerStation>(true) != null
            || prefab.GetComponentInChildren<DrinkStation>(true) != null
            || prefab.GetComponentInChildren<AssemblyStation>(true) != null
            || prefab.GetComponentInChildren<CuttingStation>(true) != null
            || prefab.GetComponentInChildren<HeatLampStation>(true) != null
            || prefab.GetComponentInChildren<PantryStation>(true) != null;
    }

    static int GetDebugStationPlacedCount(ItemDefinition item)
    {
        GameObject prefab = item.prefab;
        if (item.buildFunction == ItemDefinition.BuildFunction.Register
            || prefab.GetComponentInChildren<Register>(true) != null)
            return FindObjectsByType<Register>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
        if (prefab.GetComponentInChildren<FreezerStation>(true) != null)
            return FindObjectsByType<FreezerStation>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
        if (prefab.GetComponentInChildren<GrillStation>(true) != null)
            return FindObjectsByType<GrillStation>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
        if (prefab.GetComponentInChildren<FryerStation>(true) != null)
            return FindObjectsByType<FryerStation>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
        if (prefab.GetComponentInChildren<DrinkStation>(true) != null)
            return FindObjectsByType<DrinkStation>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
        if (prefab.GetComponentInChildren<AssemblyStation>(true) != null)
            return FindObjectsByType<AssemblyStation>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
        if (prefab.GetComponentInChildren<HeatLampStation>(true) != null)
            return FindObjectsByType<HeatLampStation>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
        if (prefab.GetComponentInChildren<PantryStation>(true) != null)
            return FindObjectsByType<PantryStation>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;

        int count = 0;
        foreach (PlacedBuildItem placed in FindObjectsByType<PlacedBuildItem>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (placed != null && placed.itemDefinition == item)
                count++;
        return count;
    }

    bool DebugPlaceFloorStation(ItemDefinition item)
    {
        BuildFootprint prefabFootprint = item.prefab != null
            ? item.prefab.GetComponent<BuildFootprint>()
            : null;
        int itemSizeX = Mathf.Max(1, item.footprintX);
        int itemSizeY = Mathf.Max(1, item.footprintY);
        int prefabSizeX = prefabFootprint != null ? Mathf.Max(1, prefabFootprint.sizeX) : 1;
        int prefabSizeY = prefabFootprint != null ? Mathf.Max(1, prefabFootprint.sizeY) : 1;
        int sizeX = Mathf.Max(itemSizeX, prefabSizeX);
        int sizeY = Mathf.Max(itemSizeY, prefabSizeY);
        // Debug layouts start against the north wall and fill toward the south.
        // Rotate the authored placement so each station faces into the kitchen.
        for (int y = grid.Height - sizeY; y >= 0; y--)
        {
            for (int x = 0; x <= grid.Width - sizeX; x++)
            {
                if (!grid.CanPlace(x, y, sizeX, sizeY)) continue;

                GameObject placed = Instantiate(item.prefab);
                placed.name = item.itemName + " (Debug)";
                placed.transform.localScale = GetPlacementScale(item);
                // The Assembly prefab is authored opposite the other floor stations.
                float southFacingYaw = item.prefab.GetComponentInChildren<AssemblyStation>(true) != null
                    ? 0f
                    : 180f;
                placed.transform.rotation = Quaternion.Euler(
                    item.placementEuler + Vector3.up * southFacingYaw);
                ConfigurePlacedObject(placed, item);
                Vector3 position = grid.GetFootprintCenter(x, y, sizeX, sizeY);
                placed.transform.position = position;
                position.y = GetYOnFloor(placed, grid.Origin.y);
                placed.transform.position = position;

                if (!grid.CanPlaceWithInteractionHighlight(x, y, sizeX, sizeY,
                    placed.GetComponent<StationInteractionTiles>(), position,
                    placed.transform.rotation))
                {
                    placed.SetActive(false);
                    Destroy(placed);
                    continue;
                }

                PlacedBuildItem marker = placed.GetComponent<PlacedBuildItem>();
                if (marker == null) marker = placed.AddComponent<PlacedBuildItem>();
                marker.itemDefinition = item;
                grid.SetOccupied(x, y, sizeX, sizeY, true);
                grid.ReserveInteractionHighlightForPlacement(
                    placed.GetComponent<StationInteractionTiles>());
                return true;
            }
        }
        return false;
    }

    const string RegisterSlotPref = "tieach.place.registerSlot";
    const string RegisterRotPref = "tieach.place.registerRot";
    const string PickupSlotPref = "tieach.place.pickupSlot";
    const string PickupRotPref = "tieach.place.pickupRot";

    static bool IsPlayerAnchoredStation(ItemDefinition item)
    {
        if (item == null || item.prefab == null) return false;
        return item.buildFunction == ItemDefinition.BuildFunction.Register
            || item.prefab.GetComponentInChildren<Register>(true) != null
            || item.prefab.GetComponentInChildren<HeatLampStation>(true) != null;
    }

    static bool IsPickupStation(ItemDefinition item)
    {
        return item != null && item.prefab != null
            && item.prefab.GetComponentInChildren<HeatLampStation>(true) != null
            && item.prefab.GetComponentInChildren<Register>(true) == null
            && item.buildFunction != ItemDefinition.BuildFunction.Register;
    }

    static void RememberCounterPlacement(ItemDefinition item, int slot, int rotation)
    {
        if (!IsPlayerAnchoredStation(item) || slot < 0) return;
        bool pickup = IsPickupStation(item);
        PlayerPrefs.SetInt(pickup ? PickupSlotPref : RegisterSlotPref, slot);
        PlayerPrefs.SetInt(pickup ? PickupRotPref : RegisterRotPref, ((rotation % 4) + 4) % 4);
    }

    static void RememberPlacedRegisterAndPickup()
    {
        foreach (CounterMountedItem mounted in FindObjectsByType<CounterMountedItem>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (mounted == null || mounted.itemDefinition == null || mounted.slotIndex < 0) continue;
            if (!IsPlayerAnchoredStation(mounted.itemDefinition)) continue;
            int rotation = MountedRotationSteps(mounted);
            RememberCounterPlacement(mounted.itemDefinition, mounted.slotIndex, rotation);
        }
    }

    static int MountedRotationSteps(CounterMountedItem mounted)
    {
        if (mounted == null || mounted.surface == null || mounted.itemDefinition == null) return 0;
        Quaternion local = Quaternion.Inverse(mounted.surface.transform.rotation) * mounted.transform.rotation;
        float delta = Mathf.DeltaAngle(mounted.itemDefinition.placementEuler.y, local.eulerAngles.y);
        return ((Mathf.RoundToInt(delta / 90f) % 4) + 4) % 4;
    }

    bool DebugPlaceCounterStation(ItemDefinition item)
    {
        int span = Mathf.Max(1, item.counterSlotSpan);
        if (IsPlayerAnchoredStation(item))
        {
            bool pickup = IsPickupStation(item);
            string slotKey = pickup ? PickupSlotPref : RegisterSlotPref;
            string rotKey = pickup ? PickupRotPref : RegisterRotPref;
            if (!PlayerPrefs.HasKey(slotKey))
                return false;
            int slot = PlayerPrefs.GetInt(slotKey);
            int rotation = PlayerPrefs.GetInt(rotKey, 0);
            return TryMountDebugStation(item, slot, span, rotation);
        }

        CounterSurface bestSurface = null;
        int bestSlot = -1;
        float northernmostZ = float.NegativeInfinity;
        foreach (CounterSurface surface in FindObjectsByType<CounterSurface>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (surface.GetComponentInParent<CounterMountedItem>() != null) continue;
            for (int slot = 0; slot <= Mathf.Max(1, surface.slotCount) - span; slot++)
            {
                if (!surface.IsSlotRangeAvailable(slot, span)) continue;
                float z = surface.GetSlotWorldCenter(slot, span).z;
                if (z <= northernmostZ) continue;
                northernmostZ = z;
                bestSurface = surface;
                bestSlot = slot;
            }
        }
        if (bestSurface == null || bestSlot < 0) return false;
        return MountDebugStation(item, bestSurface, bestSlot, 0);
    }

    bool TryMountDebugStation(ItemDefinition item, int slot, int span, int rotation)
    {
        foreach (CounterSurface surface in FindObjectsByType<CounterSurface>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (surface.GetComponentInParent<CounterMountedItem>() != null) continue;
            if (slot < 0 || slot > Mathf.Max(1, surface.slotCount) - span) continue;
            if (!surface.IsSlotRangeAvailable(slot, span)) continue;
            return MountDebugStation(item, surface, slot, rotation);
        }
        return false;
    }

    bool MountDebugStation(ItemDefinition item, CounterSurface surface, int slot, int rotation)
    {
        GameObject placed = Instantiate(item.prefab);
        placed.name = item.itemName + " (Debug)";
        ConfigurePlacedObject(placed, item);
        CounterMountedItem mounted = placed.GetComponent<CounterMountedItem>();
        if (mounted == null) mounted = placed.AddComponent<CounterMountedItem>();
        mounted.itemDefinition = item;
        PositionOnCounter(placed, item, surface, slot, rotation);
        if (!surface.Attach(mounted, slot))
        {
            Destroy(placed);
            return false;
        }
        FinalizeMountedOrientation(placed);
        grid?.ReserveInteractionHighlightForPlacement(
            placed.GetComponent<StationInteractionTiles>());

        PlacedBuildItem marker = placed.GetComponent<PlacedBuildItem>();
        if (marker == null) marker = placed.AddComponent<PlacedBuildItem>();
        marker.itemDefinition = item;
        return true;
    }

    void ApplyRecommendedStationSetup(GameObject placed, ItemDefinition item)
    {
        if (placed == null || item == null || item != placingItem
            || (recommendedRecipeOutput == null && recommendedSupplyItem == null)) return;

        bool configured = false;
        if (recommendedSupplyItem != null)
        {
            PantryStation pantry = placed.GetComponentInChildren<PantryStation>(true);
            if (pantry != null)
            {
                pantry.SetStoredItem(recommendedSupplyItem);
                configured = true;
            }
            FreezerStation freezer = placed.GetComponentInChildren<FreezerStation>(true);
            if (freezer != null)
            {
                freezer.SetStoredItem(recommendedSupplyItem);
                configured = true;
            }
        }

        if (recommendedRecipeOutput != null)
        {
            CustomerOrderConfig config = ProductionManager.Instance != null
                ? ProductionManager.Instance.orderConfig : null;
            if (config != null)
            {
                AssemblyStation assembly = placed.GetComponentInChildren<AssemblyStation>(true);
                if (assembly != null)
                {
                    AssemblyRecipeDefinition recipe = config.GetAssemblyRecipe(recommendedRecipeOutput);
                    if (recipe != null)
                    {
                        assembly.SetRecipe(recipe);
                        configured = true;
                    }
                }

                GrillStation grill = placed.GetComponentInChildren<GrillStation>(true);
                if (grill != null)
                {
                    StationProcessingRecipeDefinition recipe = config.GetGrillRecipe(recommendedRecipeOutput);
                    if (recipe != null)
                    {
                        grill.SetRecipeOutput(recommendedRecipeOutput);
                        configured = true;
                    }
                }

                FryerStation fryer = placed.GetComponentInChildren<FryerStation>(true);
                if (fryer != null)
                {
                    StationProcessingRecipeDefinition recipe = config.GetFryerRecipe(recommendedRecipeOutput);
                    if (recipe != null)
                    {
                        fryer.SetRecipeOutput(recommendedRecipeOutput);
                        configured = true;
                    }
                }

                CuttingStation cutting = placed.GetComponentInChildren<CuttingStation>(true);
                if (cutting != null)
                {
                    CuttingRecipeDefinition recipe = config.GetCuttingRecipe(recommendedRecipeOutput);
                    if (recipe != null)
                    {
                        cutting.SetRecipe(recipe);
                        configured = true;
                    }
                }
            }
        }

        // Consume the recommendation once its matching station is placed. If a
        // recipe is no longer available, avoid accidentally applying it later.
        if (configured || item == placingItem)
        {
            recommendedRecipeOutput = null;
            recommendedSupplyItem = null;
        }
    }

    void ConnectRecommendedStationFlow(GameObject placed)
    {
        GameObject anchor = recommendedFlowAnchorStation;
        bool newStationFeedsAnchor = recommendedStationFeedsAnchor;
        recommendedFlowAnchorStation = null;
        recommendedStationFeedsAnchor = false;
        if (anchor == null || placed == null || anchor == placed) return;

        ProductionManager production = ProductionManager.Instance;
        if (production == null) return;

        GameObject from = newStationFeedsAnchor ? placed : anchor;
        GameObject to = newStationFeedsAnchor ? anchor : placed;
        if (!production.TryConnectStationsIntoFlow(from, to,
            out ProductionFlowPlan flow, out string reason))
        {
            Debug.LogWarning("Could not automatically connect the recommended station: " + reason);
            Sfx.Play(SfxId.UiError);
            return;
        }

        WorkerAssignmentLinkVisuals.SetFocusedFlow(flow);
        WorkerAssignmentLinkVisuals.NotifyLinksChanged();
        FindFirstObjectByType<WorkersUI>()?.RefreshFlowOnly();
        Sfx.Play(SfxId.AssignOutput);
    }

    public static void ConfigurePlacedObject(GameObject placed, ItemDefinition item)
    {
        if (placed == null || item == null) return;

        if (item.placementSurface == ItemDefinition.PlacementSurface.Floor)
        {
            BuildFootprint footprint = placed.GetComponent<BuildFootprint>();
            // Keep authored prefab and item definition footprints consistent. The
            // larger value wins so stale metadata cannot collapse a multi-tile station.
            if (footprint == null)
            {
                footprint = placed.AddComponent<BuildFootprint>();
            }
            footprint.EnsureAtLeast(item);
            FreezerStation freezer = placed.GetComponentInChildren<FreezerStation>(true);
            if (freezer != null)
                StationNode.EnsureOn(freezer.gameObject);

            PantryStation pantry = placed.GetComponentInChildren<PantryStation>(true);
            if (pantry != null)
                StationNode.EnsureOn(pantry.gameObject);

            if (item.prefab != null && item.prefab.GetComponentInChildren<CuttingStation>(true) != null)
            {
                if (placed.GetComponent<CuttingStation>() == null)
                    placed.AddComponent<CuttingStation>();
                if (placed.GetComponent<StationInteractionTiles>() == null)
                    placed.AddComponent<StationInteractionTiles>();
                StationNode.EnsureOn(placed);
            }
        }

        if (item.placementSurface == ItemDefinition.PlacementSurface.CustomerWall
            || item.buildFunction == ItemDefinition.BuildFunction.CustomerDoor)
        {
            CustomerWallDoor door = placed.GetComponent<CustomerWallDoor>();
            if (door == null)
            {
                door = placed.AddComponent<CustomerWallDoor>();
                door.wallSide = InferDoorWall(placed.transform);
                door.role = CustomerWallDoor.DoorRole.Entrance;
            }
            door.EnsureWallCutaway();
        }

        if (item.buildFunction == ItemDefinition.BuildFunction.Counter)
        {
            if (placed.GetComponent<CounterSurface>() == null)
                placed.AddComponent<CounterSurface>();
        }
        else if (item.buildFunction == ItemDefinition.BuildFunction.Register)
        {
            if (placed.GetComponentInChildren<Collider>() == null)
                placed.AddComponent<BoxCollider>();
            Register register = placed.GetComponent<Register>();
            if (register == null) register = placed.AddComponent<Register>();
            RegisterHover hover = placed.GetComponent<RegisterHover>();
            if (hover == null) hover = placed.AddComponent<RegisterHover>();
            if (hover.rend == null) hover.rend = placed.GetComponentInChildren<Renderer>();
        }
    }

    static CustomerWallDoor.WallSide InferDoorWall(Transform placed)
    {
        float yaw = placed != null ? Mathf.Repeat(placed.eulerAngles.y, 360f) : 0f;
        if (yaw > 45f && yaw <= 135f) return CustomerWallDoor.WallSide.East;
        if (yaw > 135f && yaw <= 225f) return CustomerWallDoor.WallSide.North;
        return CustomerWallDoor.WallSide.South;
    }

    static Vector3 GetPlacementScale(ItemDefinition item)
    {
        if (item != null)
        {
            Vector3 configured = item.placementScale;
            if (Mathf.Abs(configured.x) > 0.0001f
                && Mathf.Abs(configured.y) > 0.0001f
                && Mathf.Abs(configured.z) > 0.0001f)
                return configured;
            if (item.prefab != null)
                return item.prefab.transform.localScale;
        }
        return Vector3.one;
    }

    static void FinalizeMountedOrientation(GameObject placed)
    {
        if (placed == null) return;
        Register register = placed.GetComponent<Register>();
        if (register == null) return;

        Vector3 lobby = -placed.transform.forward;
        lobby.y = 0f;
        register.queueDirection = lobby.sqrMagnitude > 0.01f ? lobby.normalized : Vector3.right;

        StationInteractionTiles tiles = placed.GetComponent<StationInteractionTiles>();
        if (tiles != null) tiles.RebuildGeneratedHighlight();
    }
}

/// <summary>Bottom build-mode actions for the current station selection.</summary>
public sealed class BuildStationActionBar : MonoBehaviour
{
    const string ObjectName = "BuildStationActionBar";
    const float TimeControlsGap = 10f;
    const float FallbackTopOffset = 122f;
    BuildPlacer placer;
    GameTimeUI timeControls;
    InventoryUI stationInventory;
    TextMeshProUGUI selectionLabel;
    TextMeshProUGUI messageLabel;
    GameObject instructionPanel;
    Button moveButton;
    Button storeButton;
    Button deleteButton;
    float messageUntil;
    bool placementInstructionActive;
    float lastCanvasWidth = -1f;
    CanvasGroup canvasGroup;
    int displayedSelectionCount = -1;
    bool displayedDragging;
    bool displayedFixedDoorSelected;
    int lastActionButtonCount = -1;
    readonly Vector3[] positionCorners = new Vector3[4];

    public bool IsPointerOver
    {
        get
        {
            RectTransform rect = transform as RectTransform;
            CanvasGroup group = GetComponent<CanvasGroup>();
            return gameObject.activeInHierarchy && (group == null || group.blocksRaycasts) && rect != null
                && RectTransformUtility.RectangleContainsScreenPoint(rect, Input.mousePosition, null);
        }
    }

    public RectTransform PlacementInstructionTarget => placementInstructionActive && instructionPanel != null
        ? instructionPanel.transform as RectTransform : null;
    public Button MoveButton => moveButton;
    public Button StoreButton => storeButton;
    public Button DeleteButton => deleteButton;

    public static BuildStationActionBar EnsureFor(BuildPlacer owner)
    {
        if (owner == null) return null;
        Canvas canvas = ResolvePlayerUICanvas();
        BuildStationActionBar existing = FindFirstObjectByType<BuildStationActionBar>(FindObjectsInactive.Include);
        if (existing != null)
        {
            // A bar can be created before PlayerUI finishes initializing or be
            // recovered from a previous UI branch. Keep it attached to the live
            // screen canvas so its own Canvas/CanvasGroup cannot strand it hidden.
            if (canvas != null && existing.transform.parent != canvas.transform)
                existing.transform.SetParent(canvas.transform, false);
            if (!existing.gameObject.activeSelf) existing.gameObject.SetActive(true);
            if (!existing.enabled) existing.enabled = true;
            existing.placer = owner;
            existing.EnsureBuilt();
            existing.Refresh();
            return existing;
        }

        if (canvas == null) return null;
        GameObject root = new GameObject(ObjectName, typeof(RectTransform), typeof(Image),
            typeof(CanvasGroup), typeof(HorizontalLayoutGroup), typeof(BuildStationActionBar));
        root.transform.SetParent(canvas.transform, false);
        BuildStationActionBar bar = root.GetComponent<BuildStationActionBar>();
        bar.placer = owner;
        bar.EnsureBuilt();
        bar.Refresh();
        return bar;
    }

    static Canvas ResolvePlayerUICanvas()
    {
        GameObject playerUI = GameObject.Find("PlayerUI");
        if (playerUI != null)
        {
            Canvas canvas = playerUI.GetComponent<Canvas>();
            if (canvas != null) return canvas;
        }

        TitleScreenController title = FindFirstObjectByType<TitleScreenController>();
        if (title != null && title.inGameUIRoot != null)
        {
            Canvas canvas = title.inGameUIRoot.GetComponent<Canvas>();
            if (canvas != null) return canvas;
        }

        Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < canvases.Length; i++)
            if (canvases[i] != null && canvases[i].isRootCanvas
                && canvases[i].renderMode != RenderMode.WorldSpace)
                return canvases[i];
        for (int i = 0; i < canvases.Length; i++)
            if (canvases[i] != null && canvases[i].renderMode != RenderMode.WorldSpace)
                return canvases[i];
        return null;
    }

    void Update()
    {
        FitToCanvasWidth();
        bool buildMode = !OnboardingTutorial.IsComplete && placer != null && placer.modeManager != null
            && (placer.modeManager.CurrentMode == GameModeManager.Mode.Build
                || MainHudTabs.IsKitchenWorkspaceOpen);
        if (canvasGroup == null)
        {
            canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null) canvasGroup = gameObject.AddComponent<CanvasGroup>();
        }
        if (!buildMode)
        {
            SetVisible(false);
            return;
        }
        PositionBelowTimeControls();
        if (messageLabel != null && messageLabel.gameObject.activeSelf && Time.unscaledTime >= messageUntil)
        {
            messageLabel.gameObject.SetActive(false);
            if (selectionLabel != null) selectionLabel.gameObject.SetActive(true);
        }
        Refresh();
        SetVisible(ShouldBeVisible());
    }

    bool ShouldBeVisible()
    {
        return !OnboardingTutorial.IsComplete && placer != null && placer.modeManager != null
            && (placer.modeManager.CurrentMode == GameModeManager.Mode.Build
                || MainHudTabs.IsKitchenWorkspaceOpen);
    }

    void SetVisible(bool visible)
    {
        if (canvasGroup == null)
        {
            canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null) canvasGroup = gameObject.AddComponent<CanvasGroup>();
        }
        canvasGroup.alpha = visible ? 1f : 0f;
        canvasGroup.interactable = visible;
        canvasGroup.blocksRaycasts = visible;
    }

    void EnsureBuilt()
    {
        // Keep the controls visible below the clock and above base HUD panels.
        // Tutorial, pause, and milestone overlays remain above this bar.
        GameUITheme.EnsureHudCanvas(transform, 3200);
        RectTransform rt = (RectTransform)transform;
        rt.anchorMin = new Vector2(0.5f, 1f);
        rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -FallbackTopOffset);
        rt.sizeDelta = new Vector2(340f, 54f);

        Image background = GetComponent<Image>();
        background.color = HudTabColors.Strip;
        background.raycastTarget = true;

        HorizontalLayoutGroup layout = GetComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(12, 12, 7, 7);
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;

        Transform instruction = transform.Find("InstructionPanel");
        if (instruction == null)
        {
            instructionPanel = new GameObject("InstructionPanel", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            instructionPanel.transform.SetParent(transform, false);
            instruction = instructionPanel.transform;
        }
        else instructionPanel = instruction.gameObject;

        LayoutElement instructionLayout = instructionPanel.GetComponent<LayoutElement>();
        instructionLayout.ignoreLayout = true;
        RectTransform instructionRect = (RectTransform)instruction;
        instructionRect.anchorMin = new Vector2(0.5f, 0f);
        instructionRect.anchorMax = new Vector2(0.5f, 0f);
        instructionRect.pivot = new Vector2(0.5f, 1f);
        instructionRect.anchoredPosition = Vector2.zero;
        instructionRect.sizeDelta = new Vector2(rt.sizeDelta.x, 54f);
        Image instructionBackground = instructionPanel.GetComponent<Image>();
        instructionBackground.color = HudTabColors.Strip;
        instructionBackground.raycastTarget = false;

        selectionLabel = instruction.Find("Selection")?.GetComponent<TextMeshProUGUI>();
        if (selectionLabel == null)
            selectionLabel = CreateLabel("Selection", 470f, instruction);
        StretchLabel(selectionLabel.rectTransform, 16f);
        selectionLabel.alignment = TextAlignmentOptions.Center;
        selectionLabel.enableAutoSizing = true;
        selectionLabel.fontSizeMin = 15f;
        selectionLabel.fontSizeMax = 17f;

        messageLabel = instruction.Find("Message")?.GetComponent<TextMeshProUGUI>();
        if (messageLabel == null)
        {
            messageLabel = CreateLabel("Message", 470f, instruction);
            StretchLabel(messageLabel.rectTransform, 16f);
            messageLabel.alignment = TextAlignmentOptions.Center;
            messageLabel.color = GameUITheme.Accent;
            messageLabel.gameObject.SetActive(false);
        }
        Button oldClearButton = transform.Find("Clear")?.GetComponent<Button>();
        if (oldClearButton != null)
        {
            if (Application.isPlaying) Destroy(oldClearButton.gameObject);
            else DestroyImmediate(oldClearButton.gameObject);
        }
        moveButton = transform.Find("Move")?.GetComponent<Button>();
        if (moveButton == null)
            moveButton = CreateButton("Move", "Move", 150f, () => placer?.BeginMoveSelected());
        deleteButton = transform.Find("Delete")?.GetComponent<Button>();
        if (deleteButton == null)
            deleteButton = CreateButton("Delete", "Delete", 150f, () => placer?.RemoveSelectedStations());
        storeButton = transform.Find("Store")?.GetComponent<Button>();
        if (storeButton == null)
            storeButton = CreateButton("Store", "Store", 100f, () => placer?.StoreSelectedStations());
        if (storeButton != null && deleteButton != null)
            storeButton.transform.SetSiblingIndex(deleteButton.transform.GetSiblingIndex());

        GameUITheme.ApplyTo(transform);
        if (moveButton != null)
        {
            Image moveImage = moveButton.GetComponent<Image>();
            if (moveImage != null) moveImage.color = GameUITheme.Positive;
            moveButton.GetComponent<GameUIThemeHoverFeedback>()?.SetBaseColor(GameUITheme.Positive);
        }
        if (deleteButton != null)
        {
            Image deleteImage = deleteButton.GetComponent<Image>();
            if (deleteImage != null) deleteImage.color = GameUITheme.Danger;
            deleteButton.GetComponent<GameUIThemeHoverFeedback>()?.SetBaseColor(GameUITheme.Danger);
        }
        if (storeButton != null)
        {
            Image storeImage = storeButton.GetComponent<Image>();
            if (storeImage != null) storeImage.color = GameUITheme.Surface;
            storeButton.GetComponent<GameUIThemeHoverFeedback>()?.SetBaseColor(GameUITheme.Surface);
        }
        FitToCanvasWidth();
        PositionBelowTimeControls();
    }

    void PositionBelowTimeControls()
    {
        RectTransform actionRect = transform as RectTransform;
        RectTransform canvasRect = transform.parent as RectTransform;
        if (actionRect == null || canvasRect == null) return;

        if (stationInventory == null)
            stationInventory = FindFirstObjectByType<InventoryUI>(FindObjectsInactive.Include);
        if (stationInventory != null && stationInventory.TryGetStationsActionPosition(
                canvasRect, out Vector2 footerPosition))
        {
            actionRect.anchoredPosition = footerPosition;
            return;
        }

        if (timeControls == null)
            timeControls = FindFirstObjectByType<GameTimeUI>(FindObjectsInactive.Include);

        float bottomY = float.PositiveInfinity;
        IncludeTimeControlBottom(timeControls != null ? timeControls.pauseButton : null,
            canvasRect, ref bottomY);
        IncludeTimeControlBottom(timeControls != null ? timeControls.playButton : null,
            canvasRect, ref bottomY);
        IncludeTimeControlBottom(timeControls != null ? timeControls.fastForwardRateButton : null,
            canvasRect, ref bottomY);
        IncludeTimeControlBottom(timeControls != null ? timeControls.fastForwardButton : null,
            canvasRect, ref bottomY);

        float anchoredY = float.IsInfinity(bottomY)
            ? -FallbackTopOffset
            : bottomY - canvasRect.rect.yMax - TimeControlsGap;
        Vector2 position = new Vector2(0f, anchoredY);
        if (actionRect.anchoredPosition != position)
            actionRect.anchoredPosition = position;
    }

    void IncludeTimeControlBottom(Button button, RectTransform canvasRect, ref float bottomY)
    {
        if (button == null || !button.gameObject.activeInHierarchy)
            return;
        RectTransform buttonRect = button.transform as RectTransform;
        if (buttonRect == null) return;

        buttonRect.GetWorldCorners(positionCorners);
        Canvas sourceCanvas = button.GetComponentInParent<Canvas>();
        Camera sourceCamera = sourceCanvas != null
            && sourceCanvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? sourceCanvas.worldCamera : null;
        Canvas targetCanvas = canvasRect.GetComponentInParent<Canvas>();
        Camera targetCamera = targetCanvas != null
            && targetCanvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? targetCanvas.worldCamera : null;
        for (int i = 0; i < positionCorners.Length; i++)
        {
            Vector2 screenPoint = RectTransformUtility.WorldToScreenPoint(sourceCamera, positionCorners[i]);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect,
                    screenPoint, targetCamera, out Vector2 localPoint))
                bottomY = Mathf.Min(bottomY, localPoint.y);
        }
    }

    void FitToCanvasWidth()
    {
        RectTransform canvasRect = transform.parent as RectTransform;
        if (canvasRect == null) return;

        float canvasWidth = canvasRect.rect.width;
        if (storeButton != null)
            storeButton.gameObject.SetActive(OnboardingTutorial.IsComplete);
        int buttonCount = storeButton != null && storeButton.gameObject.activeSelf ? 3 : 2;
        if (canvasWidth <= 0.01f || (Mathf.Abs(canvasWidth - lastCanvasWidth) < 0.5f
            && buttonCount == lastActionButtonCount)) return;
        lastCanvasWidth = canvasWidth;
        lastActionButtonCount = buttonCount;

        float width = Mathf.Min(340f, Mathf.Max(280f, canvasWidth - 16f));
        RectTransform barRect = (RectTransform)transform;
        barRect.sizeDelta = new Vector2(width, 54f);

        float buttonWidth = Mathf.Max(76f, (width - 24f - 8f * (buttonCount - 1)) / buttonCount);
        SetButtonWidth(moveButton, buttonWidth);
        SetButtonWidth(storeButton, buttonWidth);
        SetButtonWidth(deleteButton, buttonWidth);

        if (instructionPanel == null) return;
        RectTransform instructionRect = (RectTransform)instructionPanel.transform;
        float instructionWidth = Mathf.Min(720f, Mathf.Max(240f, canvasWidth - 32f));
        instructionRect.sizeDelta = new Vector2(instructionWidth, 54f);
    }

    static void SetButtonWidth(Button button, float width)
    {
        if (button == null) return;
        LayoutElement element = button.GetComponent<LayoutElement>();
        if (element == null) element = button.gameObject.AddComponent<LayoutElement>();
        element.minWidth = element.preferredWidth = width;
        element.flexibleWidth = 0f;
    }

    static void StretchLabel(RectTransform rect, float horizontalPadding)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(horizontalPadding, 0f);
        rect.offsetMax = new Vector2(-horizontalPadding, 0f);
    }

    TextMeshProUGUI CreateLabel(string objectName, float width, Transform parent = null)
    {
        GameObject go = new GameObject(objectName, typeof(RectTransform), typeof(LayoutElement), typeof(TextMeshProUGUI));
        go.transform.SetParent(parent != null ? parent : transform, false);
        LayoutElement element = go.GetComponent<LayoutElement>();
        element.minWidth = width;
        element.preferredWidth = width;
        TextMeshProUGUI label = go.GetComponent<TextMeshProUGUI>();
        label.fontSize = 15f;
        label.fontStyle = FontStyles.Bold;
        label.color = GameUITheme.TextPrimary;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Truncate;
        label.raycastTarget = false;
        return label;
    }

    Button CreateButton(string objectName, string text, float width, UnityEngine.Events.UnityAction action)
    {
        GameObject go = new GameObject(objectName, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
        go.transform.SetParent(transform, false);
        LayoutElement element = go.GetComponent<LayoutElement>();
        element.minWidth = width;
        element.preferredWidth = width;
        Button button = go.GetComponent<Button>();
        button.targetGraphic = go.GetComponent<Image>();
        button.onClick.AddListener(action);

        GameObject labelObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        labelObject.transform.SetParent(go.transform, false);
        RectTransform labelRect = (RectTransform)labelObject.transform;
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = Vector2.zero;
        labelRect.offsetMax = Vector2.zero;
        TextMeshProUGUI label = labelObject.GetComponent<TextMeshProUGUI>();
        label.text = text;
        label.fontSize = 16f;
        label.fontStyle = FontStyles.Bold;
        label.color = GameUITheme.TextPrimary;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        if (objectName == "Move")
            GameIconLibrary.ApplyToButton(button, GameIconId.Wrench, 19f, 10f);
        else if (objectName == "Clear")
            GameIconLibrary.ApplyToButton(button, GameIconId.Trash, 19f, 10f);
        return button;
    }

    public void Refresh()
    {
        if (placer == null || selectionLabel == null) return;
        int count = placer.SelectedStationCount;
        bool fixedDoorSelected = placer.HasFixedDoorSelected;
        if (!placementInstructionActive && (messageLabel == null || !messageLabel.gameObject.activeSelf)
            && (displayedSelectionCount != count || displayedDragging != placer.IsDragging
                || displayedFixedDoorSelected != fixedDoorSelected))
        {
            displayedSelectionCount = count;
            displayedDragging = placer.IsDragging;
            displayedFixedDoorSelected = fixedDoorSelected;
            selectionLabel.text = count == 0
                ? "Click a station or drag an empty tile"
                : fixedDoorSelected && count == 1 ? "Entrance door is fixed"
                : fixedDoorSelected ? count + " selected  |  Entrance door is fixed"
                : placer.IsDragging ? "Click a tile to place"
                : count == 1 ? "Double-click a station or tile to move"
                : count + " selected  |  Double-click or Move";
        }
        if (instructionPanel != null)
            instructionPanel.SetActive(count > 0 || placementInstructionActive
                || (messageLabel != null && messageLabel.gameObject.activeSelf));
        bool planPhase = GameTimeManager.Instance == null
            || !GameTimeManager.Instance.IsShiftInProgress || ShiftPlanningUI.IsPlanning;
        if (moveButton != null) moveButton.interactable = planPhase && count > 0
            && !fixedDoorSelected && !placer.IsDragging && !placer.IsPlacing;
        if (storeButton != null)
        {
            storeButton.gameObject.SetActive(OnboardingTutorial.IsComplete);
            storeButton.interactable = OnboardingTutorial.IsComplete && planPhase && count > 0
                && !fixedDoorSelected && !placer.IsDragging && !placer.IsPlacing;
        }
        bool tutorialDeleteAllowed = OnboardingTutorial.BlocksProgression && count == 1
            && placer.SelectedObjects.Count == 1
            && OnboardingTutorial.CanRemoveTutorialPurchasedPantry(placer.SelectedObjects[0]);
        if (deleteButton != null) deleteButton.interactable = (!OnboardingTutorial.BlocksProgression
            || tutorialDeleteAllowed)
            && planPhase && count > 0
            && !fixedDoorSelected && !placer.IsDragging && !placer.IsPlacing;
        SetVisible(ShouldBeVisible());
    }

    public void SetPlacementInstruction(string instruction)
    {
        placementInstructionActive = !string.IsNullOrWhiteSpace(instruction);
        displayedSelectionCount = -1;
        if (selectionLabel != null)
        {
            selectionLabel.gameObject.SetActive(true);
            if (placementInstructionActive) selectionLabel.text = instruction;
            InputPromptLibrary.ApplyInlineInstruction(
                instructionPanel != null ? instructionPanel.transform : selectionLabel.transform.parent,
                placementInstructionActive ? instruction : null);
            selectionLabel.gameObject.SetActive(!placementInstructionActive);
        }
        if (messageLabel != null && placementInstructionActive)
            messageLabel.gameObject.SetActive(false);
        Refresh();
    }

    public void ShowMessage(string message)
    {
        if (messageLabel == null) return;
        messageLabel.text = message;
        if (selectionLabel != null) selectionLabel.gameObject.SetActive(false);
        if (instructionPanel != null) instructionPanel.SetActive(true);
        messageLabel.gameObject.SetActive(true);
        messageUntil = Time.unscaledTime + 2.5f;
    }
}
