using System.Text.Json.Serialization;

namespace FinanceTracker.Apple;

/// <summary>What Swift is told and asks, made at build time as an iPad needs it.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TransactionsQuery))]
[JsonSerializable(typeof(TransactionsAnswer))]
[JsonSerializable(typeof(CategoriesAnswer))]
[JsonSerializable(typeof(AppState))]
[JsonSerializable(typeof(PaymentDetails))]
[JsonSerializable(typeof(List<SplitWish>))]
[JsonSerializable(typeof(TypedPayment))]
[JsonSerializable(typeof(ImportAnswer))]
[JsonSerializable(typeof(BanksAnswer))]
[JsonSerializable(typeof(FileRows))]
[JsonSerializable(typeof(FormatGuess))]
[JsonSerializable(typeof(FormatTry))]
[JsonSerializable(typeof(FormatWish))]
[JsonSerializable(typeof(SummaryAnswer))]
[JsonSerializable(typeof(SummaryPayments))]
[JsonSerializable(typeof(ExportWish))]
[JsonSerializable(typeof(PartnerAnswer))]
[JsonSerializable(typeof(PartnerWish))]
[JsonSerializable(typeof(PartnerTry))]
[JsonSerializable(typeof(SetupAnswer))]
[JsonSerializable(typeof(SharingWish))]
[JsonSerializable(typeof(DataWish))]
internal sealed partial class AppleJson : JsonSerializerContext;
