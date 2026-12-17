using LinguaPath.Mobile.Core.Localization;
using LinguaPath.Mobile.Core.Services;
using LinguaPath.Shared.Contracts.Billing;
using Plugin.InAppBilling;

namespace LinguaPath.Mobile.Services;

/// <summary>
/// Google Play Billing / StoreKit through Plugin.InAppBilling. The app never trusts a purchase on its own: every receipt goes to the
/// server, which checks it with the store before unlocking anything.
/// </summary>
public sealed class MauiStorePurchases : IStorePurchases
{
    private static bool IsAndroid => DeviceInfo.Current.Platform == DevicePlatform.Android;
    private static bool IsApple => DeviceInfo.Current.Platform == DevicePlatform.iOS || DeviceInfo.Current.Platform == DevicePlatform.MacCatalyst;

    public bool IsSupported => (IsAndroid || IsApple) && CrossInAppBilling.IsSupported;
    public PaymentProvider Provider => IsAndroid ? PaymentProvider.GooglePlay : IsApple ? PaymentProvider.AppStore : PaymentProvider.None;

    public string ManageSubscriptionsUrl => IsAndroid ? "https://play.google.com/store/account/subscriptions"
        : IsApple ? "https://apps.apple.com/account/subscriptions" : "";

    public Task<IReadOnlyList<StoreProduct>> ProductsAsync(IEnumerable<string> productIds, CancellationToken ct = default) =>
        WithStoreAsync<IReadOnlyList<StoreProduct>>(async billing =>
        {
            var ids = productIds.Distinct().ToArray();
            if (ids.Length == 0) return [];
            var products = await billing.GetProductInfoAsync(ItemType.Subscription, ids, ct);
            return products?.Select(p => new StoreProduct(p.ProductId, p.LocalizedPrice, null)).ToList() ?? [];
        });

    public Task<StoreReceipt?> PurchaseAsync(string productId, CancellationToken ct = default) =>
        WithStoreAsync(async billing =>
        {
            try
            {
                var purchase = await billing.PurchaseAsync(productId, ItemType.Subscription, null, null, null, ct);
                return purchase is null ? null : Receipt(purchase);
            }
            catch (InAppBillingPurchaseException ex) when (ex.PurchaseError == PurchaseError.UserCancelled)
            {
                return null;
            }
            catch (InAppBillingPurchaseException ex) when (ex.PurchaseError == PurchaseError.AlreadyOwned)
            {
                // Bought earlier (maybe on another LinguaPath account or before a reinstall): hand that purchase to the server instead.
                var owned = await billing.GetPurchasesAsync(ItemType.Subscription, ct);
                var match = owned?.FirstOrDefault(p => p.ProductId == productId);
                return match is null ? null : Receipt(match);
            }
        });

    public Task<IReadOnlyList<StoreReceipt>> OwnedAsync(CancellationToken ct = default) =>
        WithStoreAsync<IReadOnlyList<StoreReceipt>>(async billing =>
        {
            var owned = await billing.GetPurchasesAsync(ItemType.Subscription, ct);
            return owned?.Where(p => p.State is PurchaseState.Purchased or PurchaseState.Restored or PurchaseState.PaymentPending)
                .Select(Receipt).OfType<StoreReceipt>().ToList() ?? [];
        });

    public async Task FinishAsync(StoreReceipt receipt, CancellationToken ct = default)
    {
        // Google Play: acknowledge by purchase token (the server acknowledges too). App Store: finish the transaction.
        var id = IsAndroid ? receipt.Token : receipt.TransactionId;
        if (string.IsNullOrEmpty(id)) return;
        try
        {
            await WithStoreAsync(async billing =>
            {
                await billing.FinalizePurchaseAsync([id], ct);
                return true;
            });
        }
        catch (StorePurchaseException)
        {
            // Already acknowledged, or the store is busy: the server acknowledged it, and the next restore tries again.
        }
    }

    private StoreReceipt? Receipt(InAppBillingPurchase p)
    {
        var token = IsAndroid ? p.PurchaseToken : p.OriginalTransactionIdentifier ?? p.TransactionIdentifier ?? p.Id;
        return string.IsNullOrEmpty(token) ? null : new StoreReceipt(Provider, p.ProductId, token, p.TransactionIdentifier ?? p.Id);
    }

    private static async Task<T> WithStoreAsync<T>(Func<IInAppBilling, Task<T>> action)
    {
        var billing = CrossInAppBilling.Current;
        try
        {
            if (!await billing.ConnectAsync())
                throw new StorePurchaseException(Localizer.T("Plans_NoStore"));
            return await action(billing);
        }
        catch (InAppBillingPurchaseException ex)
        {
            throw new StorePurchaseException(ex.PurchaseError switch
            {
                PurchaseError.BillingUnavailable or PurchaseError.AppStoreUnavailable or PurchaseError.ServiceUnavailable => Localizer.T("Plans_NoStore"),
                PurchaseError.PaymentNotAllowed or PurchaseError.PaymentInvalid => Localizer.T("Plans_PaymentProblem"),
                _ => ex.Message
            }, ex);
        }
        finally
        {
            await billing.DisconnectAsync();
        }
    }
}
