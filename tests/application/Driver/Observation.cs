namespace Strand.ApplicationTests;

public sealed record Selection(int From, int To);
public sealed record Scene(string Id, int From, int InnerFrom, int InnerTo, int To);
public sealed record WordCount(int Own, int Total);
public sealed record Observation(Book Project, string? Path, bool Saved, string OpenId, string Text,
    Selection Selection, Scene[] Scenes, Dictionary<string, WordCount> Totals, bool Synchronized, int UndoDepth, int RedoDepth);
