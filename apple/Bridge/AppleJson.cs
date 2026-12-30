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
internal sealed partial class AppleJson : JsonSerializerContext;
