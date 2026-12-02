namespace Smajo.Epicor.POProcessor.UnitTests.TestSupport;

/// <summary>
/// Tests that use the native PDFium and Tesseract libraries. They run without parallelism so that the process-wide
/// live-handle counters used to verify disposal are not affected by other tests.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NativeCollection
{
    public const string Name = "Native libraries";
}
