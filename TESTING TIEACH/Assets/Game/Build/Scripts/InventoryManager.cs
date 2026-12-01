using System.Collections.Generic;
using UnityEngine;

public class InventoryManager : MonoBehaviour
{
    const float StationPriceIncreasePerAdditionalCopy = 0.20f;
    const int StationPriceRoundingIncrement = 5;

    public List<ItemDefinition> allItems = new List<ItemDefinition>();

    private Dictionary<ItemDefinition, int> counts = new Dictionary<ItemDefinition, int>();
    /// <summary>Current available stock for ingredients and stored stations.</summary>
    private Dictionary<ItemDefinition, int> acquired = new Dictionary<ItemDefinition, int>();
    readonly Dictionary<ItemDefinition, bool> stationDefinitionCache = new Dictionary<ItemDefinition, bool>();

    public MoneyManager money;
    public ItemDefinition SelectedItem { get; private set; }

    void Awake()
    {
        foreach (ItemDefinition stationVariant in Resources.LoadAll<ItemDefinition>("Stations"))
            if (stationVariant != null && !allItems.Contains(stationVariant))
                allItems.Add(stationVariant);

        foreach (var item in allItems)
        {
            if (item == null) continue;
            int start = IsStationItem(item) ? 0 : Mathf.Max(0, item.startingQuantity);
            counts[item] = start;
            acquired[item] = IsStationItem(item) ? 0 : start;
        }
    }

    public int GetCount(ItemDefinition item)
    {
        if (item == null) return 0;
        return counts.TryGetValue(item, out int c) ? c : 0;
    }

    /// <summary>How many copies are owned, including both placed and stored stations.</summary>
    public int GetAcquiredCount(ItemDefinition item)
    {
        if (item == null) return 0;
        return acquired.TryGetValue(item, out int c) ? c : 0;
    }

    public int GetStationFamilyAcquiredCount(ItemDefinition item)
    {
        if (item == null || !item.IsTieredStation) return GetAcquiredCount(item);
        int total = 0;
        foreach (var pair in acquired)
            if (pair.Key != null && pair.Key.IsTieredStation
                && pair.Key.stationFamily == item.stationFamily)
                total += pair.Value;
        return total;
    }

    public const int UniquePlacementPurchaseCap = 1;

    public bool IsAtUniquePlacementLimit(ItemDefinition item)
    {
        if (item == null) return true;

        // Keep the unique door and customer-wall placement rules. Processing
        // stations have no quantity cap and are limited by cost and floor space.
        bool specialPlacement = item.buildFunction == ItemDefinition.BuildFunction.CustomerDoor
            || item.placementSurface == ItemDefinition.PlacementSurface.CustomerWall;
        return specialPlacement
            && GetStationFamilyAcquiredCount(item) >= UniquePlacementPurchaseCap;
    }

    /// <summary>
    /// Shop price: the first station costs its listed base price. Each additional
    /// copy increases the price by 20% of that item's base price per previously
    /// acquired copy, rounded to the nearest $5. MK1 and MK2 share a family count.
    /// </summary>
    public int GetPurchasePrice(ItemDefinition item)
    {
        if (item == null) return 0;
        int familyCount = GetStationFamilyAcquiredCount(item);

        int basePrice = Mathf.Max(0, item.price);
        if (basePrice == 0) return 0;

        int additionalCopies = Mathf.Max(0, familyCount);
        float rawPrice = basePrice * (1f + StationPriceIncreasePerAdditionalCopy * additionalCopies);
        return Mathf.Max(0, Mathf.RoundToInt(rawPrice / StationPriceRoundingIncrement)
            * StationPriceRoundingIncrement);
    }

    public void SelectItem(ItemDefinition item)
    {
        SelectedItem = item;
    }

    public bool CanPurchase(ItemDefinition item)
    {
        return !IsShiftInProgress && item != null && !OnboardingTutorial.IsStationLocked(item)
            && !IsResearchLocked(item) && !IsAtUniquePlacementLimit(item);
    }

    public bool CanBeginPlacement(ItemDefinition item)
    {
        if (item == null || IsShiftInProgress || OnboardingTutorial.IsStationLocked(item)
            || IsResearchLocked(item)) return false;
        if (GetCount(item) > 0) return true;
        if (!CanPurchase(item)) return false;

        int price = GetPurchasePrice(item);
        if (price <= 0) return true;
        if (money == null) money = FindFirstObjectByType<MoneyManager>();
        return money != null && money.CanAfford(price);
    }

    /// <summary>Consumes owned stock or charges and records a new station as it is placed.</summary>
    public bool TryConsumeForPlacement(ItemDefinition item, out bool purchasedNow)
    {
        purchasedNow = false;
        if (item == null) return false;
        if (GetCount(item) > 0) return TryConsumeOne(item);
        if (!CanPurchase(item)) return false;

        if (money == null) money = FindFirstObjectByType<MoneyManager>();
        int price = GetPurchasePrice(item);
        if (price > 0 && (money == null || !money.TrySpend(price))) return false;

        if (!acquired.ContainsKey(item)) acquired[item] = 0;
        acquired[item] += 1;
        purchasedNow = true;
        var undo = PurchaseUndoManager.Ensure();
        if (undo != null) undo.RecordStationPurchase(item, price);
        OnboardingTutorial.NotifyTutorialStationPurchased(item, price);
        TutorialVoiceEvents.Raise(TutorialVoiceEventId.StationPurchased);
        if (item.IsTieredStation && item.stationMark >= 2)
            TutorialVoiceEvents.Raise(TutorialVoiceEventId.Mk2StationPurchased);
        TutorialVoiceEvents.Raise(TutorialVoiceEventId.CapacityInvested);
        return true;
    }

    static bool IsShiftInProgress => GameTimeManager.Instance != null
        && GameTimeManager.Instance.IsShiftInProgress;

    static bool IsResearchLocked(ItemDefinition item)
    {
        if (item == null || !item.IsTieredStation) return false;
        if (item.stationFamily == "Shake Station" && item.stationMark == 1)
            return !MilestoneFeatures.HasReached(MilestoneFeatures.RestaurantBasics);
        return item.stationMark >= 2 && !MilestoneFeatures.Mk2StationsUnlocked;
    }

    /// <summary>Called when deleting or undoing a purchase so pricing uses the remaining owned count.</summary>
    public void NotifyPurchaseUndone(ItemDefinition item)
    {
        if (item == null) return;
        if (!acquired.ContainsKey(item)) return;
        acquired[item] = Mathf.Max(0, acquired[item] - 1);
    }

    public bool TryConsumeOne(ItemDefinition item)
    {
        if (item == null) return false;
        if (OnboardingTutorial.IsStationLocked(item) || IsResearchLocked(item)) return false;
        if (!counts.TryGetValue(item, out int c)) return false;
        if (c <= 0) return false;
        counts[item] = c - 1;
        return true;
    }

    public void DebugClearEquipmentInventory()
    {
        foreach (var item in allItems)
        {
            if (item == null || item.prefab == null) continue;
            var prefab = item.prefab;
            bool equipment = item.buildFunction == ItemDefinition.BuildFunction.Register
                || prefab.GetComponentInChildren<Register>(true) != null
                || prefab.GetComponentInChildren<FreezerStation>(true) != null
                || prefab.GetComponentInChildren<GrillStation>(true) != null
                || prefab.GetComponentInChildren<FryerStation>(true) != null
                || prefab.GetComponentInChildren<DrinkStation>(true) != null
                || prefab.GetComponentInChildren<AssemblyStation>(true) != null
                || prefab.GetComponentInChildren<CuttingStation>(true) != null
                || prefab.GetComponentInChildren<HeatLampStation>(true) != null
                || prefab.GetComponentInChildren<PantryStation>(true) != null;
            if (!equipment) continue;
            counts[item] = 0;
            acquired[item] = 0;
            if (SelectedItem == item) SelectedItem = null;
        }
    }

    public void RestoreCounts(ItemDefinition item, int stored, int totalAcquired)
    {
        if (item == null) return;
        counts[item] = Mathf.Max(0, stored);
        acquired[item] = Mathf.Max(counts[item], totalAcquired);
    }

    public void RefreshPlacedStationCounts()
    {
        foreach (ItemDefinition item in allItems)
            if (IsStationItem(item)) acquired[item] = GetCount(item);

        PlacedBuildItem[] placedItems = FindObjectsByType<PlacedBuildItem>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (PlacedBuildItem placed in placedItems)
        {
            ItemDefinition item = placed != null ? placed.itemDefinition : null;
            if (!IsStationItem(item)) continue;
            acquired[item] = GetAcquiredCount(item) + 1;
        }
    }

    public void ResetToStartingInventory()
    {
        SelectedItem = null;
        foreach (ItemDefinition item in allItems)
        {
            if (item == null) continue;
            int start = IsStationItem(item) ? 0 : Mathf.Max(0, item.startingQuantity);
            counts[item] = start;
            acquired[item] = IsStationItem(item) ? 0 : start;
        }
    }

    /// <summary>Returns one owned item, including a station, to available stock.</summary>
    public void AddOne(ItemDefinition item)
    {
        if (item == null) return;
        if (!counts.ContainsKey(item)) counts[item] = 0;
        counts[item] += 1;
    }

    bool IsStationItem(ItemDefinition item)
    {
        if (item == null) return false;
        if (stationDefinitionCache.TryGetValue(item, out bool isStation)) return isStation;
        isStation = item.buildFunction == ItemDefinition.BuildFunction.Register || item.IsTieredStation;
        GameObject prefab = item.prefab;
        if (!isStation && prefab != null)
            isStation = prefab.GetComponentInChildren<Register>(true) != null
                || prefab.GetComponentInChildren<FreezerStation>(true) != null
                || prefab.GetComponentInChildren<GrillStation>(true) != null
                || prefab.GetComponentInChildren<FryerStation>(true) != null
                || prefab.GetComponentInChildren<DrinkStation>(true) != null
                || prefab.GetComponentInChildren<AssemblyStation>(true) != null
                || prefab.GetComponentInChildren<CuttingStation>(true) != null
                || prefab.GetComponentInChildren<HeatLampStation>(true) != null
                || prefab.GetComponentInChildren<PantryStation>(true) != null;
        stationDefinitionCache[item] = isStation;
        return isStation;
    }

    public bool IsStationItemDefinition(ItemDefinition item) => IsStationItem(item);
}
