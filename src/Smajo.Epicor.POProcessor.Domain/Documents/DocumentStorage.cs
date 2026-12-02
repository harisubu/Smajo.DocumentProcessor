namespace Smajo.Epicor.POProcessor.Domain.Documents;

/// <summary>Kind of an immutable file stored for a document. Persisted as text; never rename members.</summary>
public enum DocumentFileKind
{
    /// <summary>The uploaded PDF, exactly as received.</summary>
    OriginalPdf = 1,

    /// <summary>The text extraction (pages, words, coordinates) of one extraction run, which evidence word references resolve against.</summary>
    TextExtraction = 2,
}

/// <summary>State of a queued background processing job. Persisted as text; never rename members.</summary>
public enum ProcessingJobStatus
{
    Pending = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4,
}
