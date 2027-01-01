namespace SoulPilates.Modules.Payments.Contracts;

public sealed record CheckoutRequest(string ProductId, bool Card = false, bool Napas = false);
