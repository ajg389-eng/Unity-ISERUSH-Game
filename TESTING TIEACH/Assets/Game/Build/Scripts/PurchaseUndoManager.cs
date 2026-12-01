using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Retains only the latest station buy, floor expansion, worker hire, or ingredient order.
/// Once that action is undone, there is no older history to continue undoing.
/// </summary>
public class PurchaseUndoManager : MonoBehaviour
{
    public static PurchaseUndoManager Instance { get; private set; }

    struct StationRecord
    {
        public ItemDefinition item;
        public int paid;
        public GameObject placed;
    }

    struct FloorRecord
    {
        public int addWidth;
        public int addHeight;
        public int paid;
    }

    struct WorkerRecord
    {
        public KitchenEmployee employee;
        public int paid;
    }

    struct IngredientRecord
    {
        public List<ItemDefinition> items;
        public List<int> amounts;
        public int paid;
    }

    enum Kind
    {
        Station,
        Floor,
        Worker,
        Ingredient
    }

    struct Entry
    {
        public Kind kind;
        public StationRecord station;
        public FloorRecord floor;
        public WorkerRecord worker;
        public IngredientRecord ingredient;
    }

    readonly List<Entry> stack = new List<Entry>();

    public int Count => stack.Count;
    public bool CanUndo => stack.Count > 0
        && !(OnboardingTutorial.BlocksProgression
            && stack[stack.Count - 1].kind == Kind.Station);
    public bool CanUndoIngredient => stack.Count > 0 && stack[stack.Count - 1].kind == Kind.Ingredient;

    public bool TryUndoIngredient()
    {
        return CanUndoIngredient && TryUndoInternal(allowIngredientDuringShift: true);
    }

    public bool CanUndoFloor
    {
        get
        {
            return stack.Count > 0 && stack[stack.Count - 1].kind == Kind.Floor;
        }
    }

    public string PeekFloorLabel
    {
        get
        {
            if (CanUndoFloor)
                return "Undo Floor $" + stack[stack.Count - 1].floor.paid;
            return "Undo Floor";
        }
    }

    public string PeekLabel
    {
        get
        {
            if (stack.Count == 0) return "Undo";
            var e = stack[stack.Count - 1];
            if (e.kind == Kind.Floor)
                return "Undo Floor $" + e.floor.paid;
            if (e.kind == Kind.Worker)
                return "Undo Hire $" + e.worker.paid;
            if (e.kind == Kind.Ingredient)
            {
                return "Undo Ingredient Order $" + e.ingredient.paid;
            }
            string name = e.station.item != null ? e.station.item.itemName : "Station";
            return "Undo " + name + " $" + e.station.paid;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Ensure();
    }

    public static PurchaseUndoManager Ensure()
    {
        if (Instance != null)
            return Instance;

        var existing = FindFirstObjectByType<PurchaseUndoManager>();
        if (existing != null)
        {
            Instance = existing;
            return existing;
        }

        Component host = FindFirstObjectByType<InventoryManager>();
        if (host == null)
            host = FindFirstObjectByType<MoneyManager>();
        if (host == null)
            return null;

        Instance = host.gameObject.AddComponent<PurchaseUndoManager>();
        return Instance;
    }

    void Awake()
    {
        Instance = this;
    }

    void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    void Update()
    {
        if (UIInputFocusGuard.IsTyping) return;
        if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.Z))
        {
            var foodMenu = FindFirstObjectByType<IngredientsOrderUI>();
            if (foodMenu != null && foodMenu.isActiveAndEnabled)
                TryUndoIngredient();
            else if (GameTimeManager.Instance == null || !GameTimeManager.Instance.IsShiftInProgress)
                TryUndo();
        }
    }

    public void RecordStationPurchase(ItemDefinition item, int paid)
    {
        if (item == null) return;
        ReplaceLast(new Entry
        {
            kind = Kind.Station,
            station = new StationRecord { item = item, paid = Mathf.Max(0, paid), placed = null }
        });
    }

    public void NotifyStationPlaced(ItemDefinition item, GameObject placed)
    {
        if (item == null || placed == null) return;
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            var e = stack[i];
            if (e.kind != Kind.Station) continue;
            if (e.station.item != item) continue;
            if (e.station.placed != null) continue;
            e.station.placed = placed;
            stack[i] = e;
            return;
        }
    }

    public bool TryStorePlacedStation(GameObject placed)
    {
        if (placed == null || !placed.activeInHierarchy) return false;
        ItemDefinition item = placed.GetComponent<PlacedBuildItem>()?.itemDefinition
            ?? placed.GetComponent<CounterMountedItem>()?.itemDefinition
            ?? placed.GetComponent<GroundPickupStationPlacement>()?.GetItemDefinition();
        InventoryManager inventory = FindFirstObjectByType<InventoryManager>();
        if (item == null || inventory == null || !inventory.allItems.Contains(item))
            return false;

        int recordIndex = stack.FindLastIndex(entry => entry.kind == Kind.Station
            && entry.station.placed == placed);
        if (!RemovePlacedStation(placed)) return false;

        inventory.AddOne(item);
        if (recordIndex >= 0)
        {
            Entry entry = stack[recordIndex];
            entry.station.placed = null;
            stack[recordIndex] = entry;
        }
        inventory.RefreshPlacedStationCounts();
        RefreshRelatedUi();
        return true;
    }

    public bool TryDeletePlacedStation(GameObject placed, out int refund)
    {
        refund = 0;
        if (placed == null || !placed.activeInHierarchy) return false;
        ItemDefinition item = placed.GetComponent<PlacedBuildItem>()?.itemDefinition
            ?? placed.GetComponent<CounterMountedItem>()?.itemDefinition
            ?? placed.GetComponent<GroundPickupStationPlacement>()?.GetItemDefinition();
        var inventory = FindFirstObjectByType<InventoryManager>();
        if (item == null || inventory == null || !inventory.allItems.Contains(item))
            return false;

        int recordIndex = stack.FindLastIndex(entry => entry.kind == Kind.Station
            && entry.station.placed == placed);

        if (!RemovePlacedStation(placed)) return false;

        // Deleting always removes the station from the acquired count, so the
        // next copy returns to its lower price tier. Refund half the catalog
        // price, independent of the escalated price paid for this copy.
        refund = Mathf.RoundToInt(Mathf.Max(0, item.price) * 0.5f);
        inventory.NotifyPurchaseUndone(item);
        if (recordIndex >= 0)
            stack.RemoveAt(recordIndex);

        if (refund > 0)
            FindFirstObjectByType<MoneyManager>()?.AddMoney(refund);

        RefreshRelatedUi();
        return true;
    }

    public void RecordFloorExpand(int addWidth, int addHeight, int paid)
    {
        ReplaceLast(new Entry
        {
            kind = Kind.Floor,
            floor = new FloorRecord
            {
                addWidth = Mathf.Max(0, addWidth),
                addHeight = Mathf.Max(0, addHeight),
                paid = Mathf.Max(0, paid)
            }
        });
    }

    public void RecordWorkerHire(KitchenEmployee employee, int paid)
    {
        if (employee == null) return;
        ReplaceLast(new Entry
        {
            kind = Kind.Worker,
            worker = new WorkerRecord { employee = employee, paid = Mathf.Max(0, paid) }
        });
    }

    public void RecordIngredientPack(ItemDefinition item, int packSize, int paid)
    {
        if (item == null) return;
        RecordIngredientOrder(
            new List<ItemDefinition> { item },
            new List<int> { Mathf.Max(1, packSize) },
            paid);
    }

    public void RecordIngredientOrder(IReadOnlyList<ItemDefinition> items, IReadOnlyList<int> amounts, int paid)
    {
        if (items == null || amounts == null || items.Count == 0 || items.Count != amounts.Count) return;
        var recordedItems = new List<ItemDefinition>();
        var recordedAmounts = new List<int>();
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] == null || amounts[i] <= 0) continue;
            recordedItems.Add(items[i]);
            recordedAmounts.Add(amounts[i]);
        }
        if (recordedItems.Count == 0) return;
        ReplaceLast(new Entry
        {
            kind = Kind.Ingredient,
            ingredient = new IngredientRecord
            {
                items = recordedItems,
                amounts = recordedAmounts,
                paid = Mathf.Max(0, paid)
            }
        });
    }

    void ReplaceLast(Entry entry)
    {
        stack.Clear();
        stack.Add(entry);
    }

    public void ClearHistory()
    {
        stack.Clear();
    }

    public void NotifyWorkerFired(KitchenEmployee employee)
    {
        if (employee == null) return;
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            if (stack[i].kind != Kind.Worker) continue;
            if (stack[i].worker.employee != employee) continue;
            stack.RemoveAt(i);
            return;
        }
    }

    public bool TryUndo()
    {
        if (!CanUndo) return false;
        if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress) return false;
        return TryUndoInternal(allowIngredientDuringShift: false);
    }

    bool TryUndoInternal(bool allowIngredientDuringShift)
    {
        if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress
            && (!allowIngredientDuringShift || !CanUndoIngredient)) return false;
        if (stack.Count == 0)
            return false;

        var e = stack[stack.Count - 1];
        bool ok;
        switch (e.kind)
        {
            case Kind.Floor:
                ok = UndoFloor(e.floor);
                break;
            case Kind.Worker:
                ok = UndoWorker(e.worker);
                break;
            case Kind.Ingredient:
                ok = UndoIngredient(e.ingredient);
                break;
            default:
                ok = UndoStation(e.station);
                break;
        }
        if (!ok)
        {
            Sfx.Play(SfxId.UiError);
            return false;
        }

        stack.RemoveAt(stack.Count - 1);
        Sfx.Play(SfxId.EarnMoney);
        RefreshRelatedUi();
        return true;
    }

    public bool TryUndoLastFloor()
    {
        if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress) return false;
        if (!CanUndoFloor)
            return false;

        int i = stack.Count - 1;
        if (!UndoFloor(stack[i].floor))
        {
            Sfx.Play(SfxId.UiError);
            return false;
        }

        stack.RemoveAt(i);
        Sfx.Play(SfxId.EarnMoney);
        RefreshRelatedUi();
        return true;
    }

    static void RefreshRelatedUi()
    {
        var invUI = FindFirstObjectByType<InventoryUI>();
        if (invUI != null)
            invUI.RefreshAll();

        var workersUI = FindFirstObjectByType<WorkersUI>();
        if (workersUI != null)
            workersUI.Refresh();

        var ingredientsUI = FindFirstObjectByType<IngredientsOrderUI>();
        if (ingredientsUI != null)
            ingredientsUI.Refresh();
    }

    bool UndoStation(StationRecord rec)
    {
        var money = FindFirstObjectByType<MoneyManager>();
        var inventory = FindFirstObjectByType<InventoryManager>();

        if (rec.placed != null)
        {
            if (!RemovePlacedStation(rec.placed))
                return false;
            if (inventory != null)
                inventory.NotifyPurchaseUndone(rec.item);
            if (money != null)
                money.AddMoney(rec.paid);
            return true;
        }

        if (rec.item == null)
            return false;
        if (inventory == null || !inventory.TryConsumeOne(rec.item))
            return false;
        inventory?.NotifyPurchaseUndone(rec.item);
        if (money != null)
            money.AddMoney(rec.paid);
        return true;
    }

    bool UndoWorker(WorkerRecord rec)
    {
        if (rec.employee == null)
            return false;

        var production = ProductionManager.Instance != null
            ? ProductionManager.Instance
            : FindFirstObjectByType<ProductionManager>();
        if (production != null)
            production.UnregisterEmployee(rec.employee);
        Object.Destroy(rec.employee.gameObject);

        var money = FindFirstObjectByType<MoneyManager>();
        if (money != null)
            money.AddMoney(rec.paid);
        return true;
    }

    bool UndoIngredient(IngredientRecord rec)
    {
        var kitchen = KitchenInventory.Instance != null
            ? KitchenInventory.Instance
            : FindFirstObjectByType<KitchenInventory>();
        if (kitchen == null || rec.items == null || rec.amounts == null || rec.items.Count != rec.amounts.Count)
            return false;

        var delivery = IngredientDeliveryService.Instance;
        if (delivery != null && delivery.TryCancelOrder(rec.items, rec.amounts))
        {
            var moneyRefund = FindFirstObjectByType<MoneyManager>();
            if (moneyRefund != null)
                moneyRefund.AddMoney(rec.paid);
            return true;
        }

        for (int i = 0; i < rec.items.Count; i++)
            if (!kitchen.HasStoredStock(rec.items[i], rec.amounts[i]))
                return false;

        for (int i = 0; i < rec.items.Count; i++)
            if (!kitchen.TryRemovePurchasedStock(rec.items[i], rec.amounts[i]))
                return false;

        var money = FindFirstObjectByType<MoneyManager>();
        if (money != null)
            money.AddMoney(rec.paid);
        return true;
    }

    bool UndoFloor(FloorRecord rec)
    {
        var grid = GridManager.Instance != null ? GridManager.Instance : FindFirstObjectByType<GridManager>();
        var money = FindFirstObjectByType<MoneyManager>();
        if (grid == null)
            return false;
        if (!grid.TryShrink(rec.addWidth, rec.addHeight))
            return false;
        if (money != null)
            money.AddMoney(rec.paid);
        return true;
    }

    static bool RemovePlacedStation(GameObject go)
    {
        if (HasMountedStations(go)) return false;

        var grid = GridManager.Instance != null ? GridManager.Instance : FindFirstObjectByType<GridManager>();
        var placer = FindFirstObjectByType<BuildPlacer>();
        if (placer != null && placer.IsDragging)
            placer.CancelDrag();

        var mounted = go.GetComponent<CounterMountedItem>();
        if (mounted != null)
        {
            mounted.surface?.Release(mounted);
            go.transform.SetParent(null, true);
        }
        else if (grid != null && go.GetComponent<CustomerWallDoor>() == null)
        {
            var fp = go.GetComponent<BuildFootprint>();
            if (fp != null) fp.EnsureMatchesPlacedItem();
            int sizeX = Mathf.Max(1, fp != null ? fp.sizeX : 1);
            int sizeY = Mathf.Max(1, fp != null ? fp.sizeY : 1);
            float ay = go.transform.eulerAngles.y;
            int rot = (Mathf.RoundToInt(ay / 90f) % 4 + 4) % 4;
            if (rot == 1 || rot == 3)
            {
                int t = sizeX;
                sizeX = sizeY;
                sizeY = t;
            }

            float cx = (go.transform.position.x - grid.Origin.x) / grid.cellSize;
            float cy = (go.transform.position.z - grid.Origin.z) / grid.cellSize;
            int ox = Mathf.RoundToInt(cx - sizeX * 0.5f);
            int oy = Mathf.RoundToInt(cy - sizeY * 0.5f);
            if (ox >= 0 && oy >= 0 && ox + sizeX <= grid.Width && oy + sizeY <= grid.Height)
                grid.SetOccupied(ox, oy, sizeX, sizeY, false);
        }

        go.SetActive(false);
        Object.Destroy(go);
        return true;
    }

    internal static bool HasMountedStations(GameObject placed) =>
        placed.GetComponent<CounterSurface>() != null
        && placed.GetComponentInChildren<CounterMountedItem>(true) != null;
}
