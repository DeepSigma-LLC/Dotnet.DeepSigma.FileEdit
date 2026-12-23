using System.Diagnostics.CodeAnalysis;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Either a value to continue with, or the result the operation ends with (usually a failure). Used for every step
/// of the pipeline (load, plan, prepare), so each step is one line: <c>if (!x.TryGet(out var v, out var r)) return r;</c>
/// </summary>
internal union Outcome<T>(T, EditResult) where T : class
{
    /// <summary>True with the value to continue with; false with the result to return.</summary>
    public bool TryGet([NotNullWhen(true)] out T? value, [NotNullWhen(false)] out EditResult? result)
    {
        value = Value as T;
        result = Value as EditResult;
        return value is not null;
    }
}
