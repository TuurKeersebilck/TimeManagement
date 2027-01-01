namespace TimeManagementBackend.Exceptions;

/// <summary>Thrown when a settlement's balance is no longer the one the admin decided on.</summary>
public class SettlementChangedException(string message) : Exception(message);
