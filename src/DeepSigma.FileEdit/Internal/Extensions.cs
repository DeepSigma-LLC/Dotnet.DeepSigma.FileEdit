namespace DeepSigma.FileEdit.Internal;

internal static class ExceptionExtensions
{
    extension(Exception ex)
    {
        /// <summary>An expected file-system failure (access denied, in use, ...) to report as a result, not throw.</summary>
        internal bool IsIoError => ex is IOException or UnauthorizedAccessException;
    }
}
