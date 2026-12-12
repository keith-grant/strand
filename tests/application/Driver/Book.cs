using Microsoft.Data.Sqlite;
using NUnit.Framework;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Strand.ApplicationTests;

public sealed record NarrativeNode(string Id, string Title, string Prose);

// A file reader and fixture description, not a second implementation of Strand's editing logic.
public sealed class Book
{
    public string Root { get; set; } = "";
    public List<NarrativeNode> Nodes { get; set; } = [];
    public List<string> Words { get; set; } = [];
    public Dictionary<string, JsonElement> Settings { get; set; } = new() {
        ["grammar"] = JsonSerializer.SerializeToElement(true), ["grammarOffRules"] = JsonSerializer.SerializeToElement(Array.Empty<string>())
    };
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
        using (var rows = command.ExecuteReader()) while (rows.Read()) book.Nodes.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2)));
        command.CommandText = "SELECT word FROM dictionary";
        using (var rows = command.ExecuteReader()) while (rows.Read()) book.Words.Add(rows.GetString(0));
        command.CommandText = "SELECT key,value FROM settings";
        using (var rows = command.ExecuteReader()) while (rows.Read()) book.Settings[rows.GetString(0)] = JsonSerializer.Deserialize<JsonElement>(rows.GetString(1));
        return book;
    }
    public void Write(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TABLE project (singleton INTEGER PRIMARY KEY CHECK(singleton=1),root TEXT NOT NULL); CREATE TABLE nodes (id TEXT PRIMARY KEY,title TEXT NOT NULL,prose TEXT NOT NULL); CREATE TABLE dictionary (word TEXT PRIMARY KEY); CREATE TABLE settings (key TEXT PRIMARY KEY,value TEXT NOT NULL); PRAGMA user_version=2;";
        command.ExecuteNonQuery();
        void Insert(string sql, params object[] values) {
            command.Parameters.Clear(); command.CommandText = sql;
            for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$p" + i, values[i]);
            command.ExecuteNonQuery();
        }
        Insert("INSERT INTO project VALUES(1,$p0)", Root);
        foreach (var n in Nodes) Insert("INSERT INTO nodes VALUES($p0,$p1,$p2)", n.Id,n.Title,n.Prose);
        foreach (var word in Words) Insert("INSERT INTO dictionary VALUES($p0)", word);
        foreach (var setting in Settings) Insert("INSERT INTO settings VALUES($p0,$p1)", setting.Key, setting.Value.GetRawText());
    }
}
