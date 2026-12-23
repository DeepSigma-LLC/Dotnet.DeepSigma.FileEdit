namespace DeepSigma.FileEdit;

/// <summary>What a <see cref="LineEdit"/> does.</summary>
public enum LineEditKind
{
    /// <summary>Insert new lines before <see cref="LineEdit.StartLine"/>.</summary>
    Insert,

    /// <summary>Replace lines <see cref="LineEdit.StartLine"/> through <see cref="LineEdit.EndLine"/>.</summary>
    Replace,

    /// <summary>Delete lines <see cref="LineEdit.StartLine"/> through <see cref="LineEdit.EndLine"/>.</summary>
    Delete,
}
