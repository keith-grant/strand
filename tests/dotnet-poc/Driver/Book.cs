using Microsoft.Data.Sqlite;
using NUnit.Framework;
using System.Text.RegularExpressions;

namespace Strand.ApplicationPoc;

public sealed record NarrativeNode(string Id, string Title, string Prose);

// A file reader and fixture description, not a second implementation of Strand's editing logic.
public sealed class Book
{
    public string Root { get; set; } = "";
    public List<NarrativeNode> Nodes { get; } = [];
    public static readonly Regex Reference = new(@"\{\{node:([A-Za-z0-9-]+)\}\}");
    public NarrativeNode Node(string title) => Nodes.Single(n => n.Title == title);
    public string Add(string title, string prose = "")
    {
        var id = Guid.NewGuid().ToString();
        Nodes.Add(new(id, title, prose));
        if (Root == "") Root = id;
        return "{{node:" + id + "}}";
    }
    public void Set(string title, string prose)
    {
        var n = Node(title);
        Nodes[Nodes.IndexOf(n)] = n with { Prose = prose };
    }
    public string Owned(string title) => Reference.Replace(Node(title).Prose, "");
    public string[] Children(string title) => Reference.Matches(Node(title).Prose)
        .Select(m => Nodes.Single(n => n.Id == m.Groups[1].Value).Title).ToArray();
    public string Compose(string? id = null) => Reference.Replace(Nodes.Single(n => n.Id == (id ?? Root)).Prose,
        m => Compose(m.Groups[1].Value));
    public void AssertValid()
    {
        var seen = new HashSet<string>();
        void Visit(string id)
        {
            Assert.That(seen.Add(id), Is.True, "Repeated node or cycle");
            var n = Nodes.Single(n => n.Id == id);
            foreach (Match m in Reference.Matches(n.Prose)) Visit(m.Groups[1].Value);
        }
        Visit(Root);
        Assert.That(seen.Count, Is.EqualTo(Nodes.Count), "Unreachable or duplicate nodes");
    }
    public static Book Read(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT root FROM project WHERE singleton=1";
        var book = new Book { Root = (string)command.ExecuteScalar()! };
        command.CommandText = "SELECT id,title,prose FROM nodes";
        using var rows = command.ExecuteReader();
        while (rows.Read()) book.Nodes.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2)));
        return book;
    }
}
