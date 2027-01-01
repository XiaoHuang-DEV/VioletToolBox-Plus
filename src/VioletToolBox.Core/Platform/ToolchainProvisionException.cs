namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Failure of a runtime toolchain provisioning step. The message is a readable
    /// Chinese status for the UI; the underlying exception stays as the inner
    /// exception for local logging only and must not be surfaced verbatim.
    /// </summary>
    public sealed class ToolchainProvisionException : Exception
    {
    /// <summary>Creates a provisioning failure with a UI-facing Chinese message.</summary>
    public ToolchainProvisionException(string message) : base(message)
    {
    }

    /// <summary>Creates a provisioning failure that wraps a lower-level cause.</summary>
    public ToolchainProvisionException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
}
