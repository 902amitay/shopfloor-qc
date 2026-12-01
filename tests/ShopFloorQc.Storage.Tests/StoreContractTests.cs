namespace ShopFloorQc.Storage.Tests;

public class InMemoryStoreContractTests
{
    private readonly InMemoryQcStore _store = new();

    [Fact] public Task Measurements_MostRecentN_ReturnedOldestFirst() => StoreContract.Measurements_MostRecentN_ReturnedOldestFirst(_store);

    [Fact] public Task Measurements_Window_FromInclusive_ToExclusive() => StoreContract.Measurements_Window_FromInclusive_ToExclusive(_store);

    [Fact] public Task Measurements_UnknownCharacteristic_IsEmpty() => StoreContract.Measurements_UnknownCharacteristic_IsEmpty(_store);

    [Fact] public Task Names_AreCaseSensitive() => StoreContract.Names_AreCaseSensitive(_store);

    [Fact] public Task Timestamps_WithOffset_RoundTripAsSameInstant() => StoreContract.Timestamps_WithOffset_RoundTripAsSameInstant(_store);

    [Fact] public Task Characteristics_CountAndLast_FilteredAndOrdered() => StoreContract.Characteristics_CountAndLast_FilteredAndOrdered(_store);

    [Fact] public Task Limits_Missing_IsNull_Upsert_Replaces() => StoreContract.Limits_Missing_IsNull_Upsert_Replaces(_store);

    [Fact] public Task DeviceStatus_Upsert_Replaces_OrderedOrdinal() => StoreContract.DeviceStatus_Upsert_Replaces_OrderedOrdinal(_store);

    [Fact] public Task Violations_NewestFirst_Filtered_Windowed_Limited() => StoreContract.Violations_NewestFirst_Filtered_Windowed_Limited(_store);

    [Fact] public Task Alerts_CreatedWithViolations_FilteredPagedAndAcknowledged() => StoreContract.Alerts_CreatedWithViolations_FilteredPagedAndAcknowledged(_store);

    [Fact] public Task Alerts_RejectDisallowedNotes_AndTruncateAcknowledgedAt() => StoreContract.Alerts_RejectDisallowedNotes_AndTruncateAcknowledgedAt(_store);

    [Fact] public Task EmptyBatches_AreNoOps_AndPingSucceeds() => StoreContract.EmptyBatches_AreNoOps_AndPingSucceeds(_store);
}

/// <summary>Same contract against PostgreSQL 17 (fresh migrated database per test).</summary>
public class PostgresStoreContractTests
{
    private static async Task Run(Func<IQcStore, Task> test)
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        await test(db.CreateStore());
    }

    [PostgresFact] public Task Measurements_MostRecentN_ReturnedOldestFirst() => Run(StoreContract.Measurements_MostRecentN_ReturnedOldestFirst);

    [PostgresFact] public Task Measurements_Window_FromInclusive_ToExclusive() => Run(StoreContract.Measurements_Window_FromInclusive_ToExclusive);

    [PostgresFact] public Task Measurements_UnknownCharacteristic_IsEmpty() => Run(StoreContract.Measurements_UnknownCharacteristic_IsEmpty);

    [PostgresFact] public Task Names_AreCaseSensitive() => Run(StoreContract.Names_AreCaseSensitive);

    [PostgresFact] public Task Timestamps_WithOffset_RoundTripAsSameInstant() => Run(StoreContract.Timestamps_WithOffset_RoundTripAsSameInstant);

    [PostgresFact] public Task Characteristics_CountAndLast_FilteredAndOrdered() => Run(StoreContract.Characteristics_CountAndLast_FilteredAndOrdered);

    [PostgresFact] public Task Limits_Missing_IsNull_Upsert_Replaces() => Run(StoreContract.Limits_Missing_IsNull_Upsert_Replaces);

    [PostgresFact] public Task DeviceStatus_Upsert_Replaces_OrderedOrdinal() => Run(StoreContract.DeviceStatus_Upsert_Replaces_OrderedOrdinal);

    [PostgresFact] public Task Violations_NewestFirst_Filtered_Windowed_Limited() => Run(StoreContract.Violations_NewestFirst_Filtered_Windowed_Limited);

    [PostgresFact] public Task Alerts_CreatedWithViolations_FilteredPagedAndAcknowledged() => Run(StoreContract.Alerts_CreatedWithViolations_FilteredPagedAndAcknowledged);

    [PostgresFact] public Task Alerts_RejectDisallowedNotes_AndTruncateAcknowledgedAt() => Run(StoreContract.Alerts_RejectDisallowedNotes_AndTruncateAcknowledgedAt);

    [PostgresFact] public Task EmptyBatches_AreNoOps_AndPingSucceeds() => Run(StoreContract.EmptyBatches_AreNoOps_AndPingSucceeds);
}
