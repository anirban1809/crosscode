namespace Crosscode.Core;

/// <summary>A problem to show to the user. The message says what to do next.</summary>
public class CrosscodeError(string message) : Exception(message);
