using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Radzen;
using Vakthund.Shared.Models;
using Vakthund.UI.Models;
using Vakthund.UI.Services.Interfaces;
using Vakthund.UI.Options;
using Vakthund.UI.Services;

namespace Vakthund.Tests.Services;

public class AuditDiskStoreTests : IDisposable
{
    private readonly string _dbPath =
        Path.Combine(Path.GetTempPath(), $"vakthund_test_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    private AuditDiskStore Store(string retention = "", int max = 0) =>
        new(Options.Create(new UiOptions
        {
            StoragePath = _dbPath,
            Retention = retention,
            MaxStoredAuditEntries = max
        }));

    [Fact]
    public void Add_Get_RoundTripsAllFields()
    {
        AuditEntry entry = new()
        {
            Timestamp = DateTimeOffset.UtcNow,
            Scheme = "https",
            Host = "example.com",
            IncomingHost = "api.example.com",
            Path = "/api/test",
            Query = "?foo=bar",
            Method = "POST",
            ClientIp = "203.0.113.42",
            Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer token" },
            Cookies = new Dictionary<string, string> { ["session"] = "abc" },
            Queries = new Dictionary<string, string> { ["foo"] = "bar" },
            ContentType = "application/json",
            Body = """{"key":"value"}""",
            ResponseContentType = "application/json",
            ResponseBody = """{"result":"ok"}""",
            StatusCode = 200,
            TargetDurationMs = 500,
            DurationMs = 123,
            Upstreamed = true
        };

        Store().Add(entry);
        AuditEntry? result = Store().Get(entry.Id);

        Assert.NotNull(result);
        Assert.Equal(entry.Id, result.Id);
        Assert.Equal(entry.Timestamp, result.Timestamp);
        Assert.Equal(entry.Scheme, result.Scheme);
        Assert.Equal(entry.Host, result.Host);
        Assert.Equal(entry.IncomingHost, result.IncomingHost);
        Assert.Equal(entry.Path, result.Path);
        Assert.Equal(entry.Query, result.Query);
        Assert.Equal(entry.Method, result.Method);
        Assert.Equal(entry.ClientIp, result.ClientIp);
        Assert.Equal(entry.Headers, result.Headers);
        Assert.Equal(entry.Cookies, result.Cookies);
        Assert.Equal(entry.Queries, result.Queries);
        Assert.Equal(entry.ContentType, result.ContentType);
        Assert.Equal(entry.Body, result.Body);
        Assert.Equal(entry.ResponseContentType, result.ResponseContentType);
        Assert.Equal(entry.ResponseBody, result.ResponseBody);
        Assert.Equal(entry.StatusCode, result.StatusCode);
        Assert.Equal(entry.TargetDurationMs, result.TargetDurationMs);
        Assert.Equal(entry.DurationMs, result.DurationMs);
        Assert.True(result.Upstreamed);
    }

    [Fact]
    public void Add_Get_RoundTripsNullableFieldsAsNull()
    {
        AuditEntry entry = Entry();

        Store().Add(entry);
        AuditEntry? result = Store().Get(entry.Id);

        Assert.NotNull(result);
        Assert.Null(result.Host);
        Assert.Null(result.IncomingHost);
        Assert.Null(result.Query);
        Assert.Null(result.ClientIp);
        Assert.Null(result.ContentType);
        Assert.Null(result.Body);
        Assert.Null(result.ResponseContentType);
        Assert.Null(result.ResponseBody);
        Assert.Null(result.StatusCode);
        Assert.Null(result.TargetDurationMs);
        Assert.Null(result.MatchedRoute);
    }

    [Fact]
    public void Add_Get_RoundTripsMatchedRoute()
    {
        AuditEntry entry = Entry();
        entry.MatchedRoute = new ProxyRouteInfo
        {
            Path = "/api/**",
            Target = "https://backend.internal",
            Timeout = "1h",
            Priority = 10,
            Hosts = ["api.example.test"],
            Ips = ["203.0.113.*"],
            Auth = new AuthExpectation
            {
                Subject = "user-123",
                Issuer = "https://auth.example.com",
                Audience = "my-api",
                Scopes = ["read:users"],
                Jwe = new JweDecryptionConfig { KeyType = JweKeyType.Symmetric, Key = "secret" }
            }
        };

        Store().Add(entry);
        AuditEntry? result = Store().Get(entry.Id);

        Assert.NotNull(result?.MatchedRoute);
        Assert.Equal("/api/**", result.MatchedRoute.Path);
        Assert.Equal("https://backend.internal", result.MatchedRoute.Target);
        Assert.Equal("1h", result.MatchedRoute.Timeout);
        Assert.Equal(10, result.MatchedRoute.Priority);
        Assert.Equal(["api.example.test"], result.MatchedRoute.Hosts);
        Assert.Equal(["203.0.113.*"], result.MatchedRoute.Ips);
        AuthExpectation auth = Assert.IsType<AuthExpectation>(result.MatchedRoute.Auth);
        JweDecryptionConfig jwe = Assert.IsType<JweDecryptionConfig>(auth.Jwe);
        Assert.Equal("user-123", auth.Subject);
        Assert.Equal("https://auth.example.com", auth.Issuer);
        Assert.Equal("my-api", auth.Audience);
        Assert.Equal(["read:users"], auth.Scopes);
        Assert.Equal(JweKeyType.Symmetric, jwe.KeyType);
        Assert.Equal("secret", jwe.Key);
    }

    [Fact]
    public void Get_ReturnsNull_WhenNotFound()
    {
        Assert.Null(Store().Get(Guid.NewGuid()));
    }

    [Fact]
    public void All_ReturnsEntriesOrderedByTimestampDescending()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AuditEntry oldest = Entry(now.AddMinutes(-2));
        AuditEntry newest = Entry(now);
        AuditEntry middle = Entry(now.AddMinutes(-1));

        Store().AddRange([oldest, newest, middle]);

        Assert.Equal([newest.Id, middle.Id, oldest.Id], Store().All.Select(e => e.Id));
    }

    [Fact]
    public void Count_ReturnsNumberOfStoredEntries()
    {
        Store().AddRange([Entry(), Entry(), Entry()]);

        Assert.Equal(3, Store().Count);
    }

    [Fact]
    public void Delete_RemovesSelectedEntries()
    {
        AuditDiskStore store = Store();
        AuditEntry keep = Entry();
        AuditEntry remove = Entry();
        store.AddRange([keep, remove]);

        int deleted = store.Delete([remove.Id, Guid.NewGuid()]);

        Assert.Equal(1, deleted);
        Assert.NotNull(store.Get(keep.Id));
        Assert.Null(store.Get(remove.Id));
    }

    [Fact]
    public void StatusCounts_GroupsStoredStatusCodes()
    {
        AuditDiskStore store = Store();
        store.AddRange([Entry(statusCode: 200), Entry(statusCode: 200), Entry(statusCode: 500), Entry(statusCode: null)]);

        IReadOnlyDictionary<int, int> statusCounts = store.StatusCounts;

        Assert.Equal(2, statusCounts[200]);
        Assert.Equal(1, statusCounts[500]);
        Assert.False(statusCounts.ContainsKey(0));
    }

    [Fact]
    public void StatusCounts_ExcludesNonUpstreamedEntries()
    {
        AuditDiskStore store = Store();
        store.AddRange([
            Entry(statusCode: 200, upstreamed: true),
            Entry(statusCode: 401, upstreamed: false),
            Entry(statusCode: 403, upstreamed: false)
        ]);

        IReadOnlyDictionary<int, int> statusCounts = store.StatusCounts;

        Assert.Equal(1, statusCounts[200]);
        Assert.False(statusCounts.ContainsKey(401));
        Assert.False(statusCounts.ContainsKey(403));
    }

    [Fact]
    public void Latest_ReturnsMostRecentEntry()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AuditEntry newest = Entry(now);

        Store().AddRange([Entry(now.AddMinutes(-2)), newest, Entry(now.AddMinutes(-1))]);

        Assert.Equal(newest.Id, Store().Latest()?.Id);
    }

    [Fact]
    public void AddRange_ReplacesEntryWithSameId()
    {
        Guid id = Guid.NewGuid();

        Store().AddRange([Entry(path: "/before", id: id), Entry(path: "/after", id: id)]);

        AuditEntry stored = Assert.Single(Store().All);
        Assert.Equal("/after", stored.Path);
    }

    [Fact]
    public void Add_TrimsOldestEntries_WhenCapacityExceeded()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AuditEntry oldest = Entry(now.AddMinutes(-3));
        AuditEntry newest = Entry(now);
        AuditEntry middle = Entry(now.AddMinutes(-1));
        AuditDiskStore store = Store(max: 2);

        store.Add(oldest);
        store.Add(newest);
        store.Add(middle);

        Assert.Null(store.Get(oldest.Id));
        Assert.Equal([newest.Id, middle.Id], store.All.Select(e => e.Id));
    }

    [Fact]
    public void Add_RemovesEntriesOlderThanRetention()
    {
        AuditEntry recent = Entry(DateTimeOffset.UtcNow.AddMinutes(-30));
        AuditEntry expired = Entry(DateTimeOffset.UtcNow.AddHours(-2));
        AuditDiskStore store = Store(retention: "1h");

        store.Add(recent);
        store.Add(expired);

        Assert.NotNull(store.Get(recent.Id));
        Assert.Null(store.Get(expired.Id));
    }

    [Fact]
    public void EnsureCreated_MigratesExistingDatabaseWithoutUpstreamed()
    {
        using (SqliteConnection conn = new($"Data Source={_dbPath}"))
        {
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                              CREATE TABLE AuditEntries (
                                  Id TEXT NOT NULL PRIMARY KEY,
                                  Timestamp TEXT NOT NULL,
                                  Scheme TEXT NOT NULL,
                                  Host TEXT NULL,
                                  Path TEXT NOT NULL,
                                  Query TEXT NULL,
                                  Method TEXT NOT NULL,
                                  ClientIp TEXT NULL,
                                  HeadersJson TEXT NOT NULL,
                                  CookiesJson TEXT NOT NULL,
                                  QueriesJson TEXT NOT NULL,
                                  ContentType TEXT NULL,
                                  Body TEXT NULL,
                                  ResponseContentType TEXT NULL,
                                  ResponseBody TEXT NULL,
                                  StatusCode INTEGER NULL,
                                  TargetDurationMs INTEGER NULL,
                                  DurationMs INTEGER NOT NULL,
                                  MatchedRouteJson TEXT NULL
                              );
                              INSERT INTO AuditEntries (Id, Timestamp, Scheme, Path, Method, HeadersJson, CookiesJson, QueriesJson, DurationMs)
                              VALUES ('00000000-0000-0000-0000-000000000001', '2024-01-01T00:00:00+00:00', 'https', '/legacy', 'GET', '{}', '{}', '{}', 0);
                              """;
            cmd.ExecuteNonQuery();
        }

        AuditEntry? legacy = Store().Get(Guid.Parse("00000000-0000-0000-0000-000000000001"));

        Assert.NotNull(legacy);
        Assert.True(legacy.Upstreamed);
    }

    [Fact]
    public void EnsureCreated_MigratesExistingDatabaseWithoutMatchedRouteJson()
    {
        using (SqliteConnection conn = new($"Data Source={_dbPath}"))
        {
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                              CREATE TABLE AuditEntries (
                                  Id TEXT NOT NULL PRIMARY KEY,
                                  Timestamp TEXT NOT NULL,
                                  Scheme TEXT NOT NULL,
                                  Host TEXT NULL,
                                  Path TEXT NOT NULL,
                                  Query TEXT NULL,
                                  Method TEXT NOT NULL,
                                  HeadersJson TEXT NOT NULL,
                                  CookiesJson TEXT NOT NULL,
                                  QueriesJson TEXT NOT NULL,
                                  ContentType TEXT NULL,
                                  Body TEXT NULL,
                                  ResponseContentType TEXT NULL,
                                  ResponseBody TEXT NULL,
                                  StatusCode INTEGER NULL,
                                  TargetDurationMs INTEGER NULL,
                                  DurationMs INTEGER NOT NULL
                              );
                              """;
            cmd.ExecuteNonQuery();
        }

        AuditEntry entry = Entry();
        entry.ClientIp = "203.0.113.42";
        entry.MatchedRoute = new ProxyRouteInfo { Path = "/api/**", Target = "https://backend" };
        AuditDiskStore store = Store();

        store.Add(entry);

        Assert.Equal("/api/**", store.Get(entry.Id)?.MatchedRoute?.Path);
        Assert.Equal("203.0.113.42", store.Get(entry.Id)?.ClientIp);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadPage_FiltersAndSortsBeforePaging(bool disk)
    {
        IAuditStore store = disk ? Store() : new AuditMemoryStore(Options.Create(new UiOptions()));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AuditEntry first = Entry(now, "/api/one", statusCode: 200);
        AuditEntry second = Entry(now.AddSeconds(-1), "/api/two", statusCode: 201);
        first.IncomingHost = "shop.example";
        second.IncomingHost = "api.example";
        store.AddRange([first, second, Entry(now.AddSeconds(-2), "/api/three", statusCode: 500), Entry(now.AddSeconds(-3), "/other", statusCode: 200)]);
        AuditPage latest = store.ReadPage(new AuditPageQuery(0, 1, string.Empty, [], []));
        Assert.Equal(first.Id, Assert.Single(latest.Rows).Id);
        Assert.Equal(4, latest.Matches);
        Assert.Equal(AuditSummary.FromEntry(second), Assert.Single(store.ReadPage(new AuditPageQuery(1, 1, string.Empty, [], [])).Rows));
        var filter = new FilterDescriptor { Property = "StatusCode", FilterOperator = FilterOperator.LessThan, FilterValue = 400, Type = typeof(int?) };
        var sort = new SortDescriptor { Property = "StatusCode", SortOrder = SortOrder.Descending };
        AuditPage page = store.ReadPage(new AuditPageQuery(1, 1, " API ", [filter], [sort]));
        Assert.Equal(4, page.Total);
        Assert.Equal(2, page.Matches);
        Assert.Equal(first.Id, Assert.Single(page.Rows).Id);
        Assert.Equal(1, store.ReadPage(new AuditPageQuery(0, 10, "201", [], [])).Matches);
        Assert.Empty(store.ReadPage(new AuditPageQuery(0, 10, "%_", [], [])).Rows);
        var date = new FilterDescriptor { Property = "Timestamp", FilterOperator = FilterOperator.GreaterThan, FilterValue = second.Timestamp, Type = typeof(DateTimeOffset) };
        Assert.Equal(first.Id, Assert.Single(store.ReadPage(new AuditPageQuery(0, 10, string.Empty, [date], [])).Rows).Id);
        Assert.Equal(first.Id, Assert.Single(store.ReadPage(new AuditPageQuery(0, 10, "SHOP.EXAMPLE", [], [])).Rows).Id);
        var domain = new FilterDescriptor { Property = nameof(AuditSummary.IncomingHost), FilterOperator = FilterOperator.Equals, FilterValue = "api.example", Type = typeof(string) };
        Assert.Equal(second.Id, Assert.Single(store.ReadPage(new AuditPageQuery(0, 10, string.Empty, [domain], [])).Rows).Id);
        var path = new FilterDescriptor { Property = "Path", FilterOperator = FilterOperator.Contains, FilterValue = "two", Type = typeof(string) };
        Assert.Equal(second.Id, Assert.Single(store.ReadPage(new AuditPageQuery(0, 10, string.Empty, [path], [])).Rows).Id);
    }
    [Fact]
    public void Counts_TrackReplacementRetentionAndDeletionAcrossReopen()
    {
        AuditDiskStore store = Store(max: 2);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AuditEntry current = Entry(now, statusCode: 200);
        store.AddRange([Entry(now.AddSeconds(-1), statusCode: 400), current, Entry(now.AddSeconds(1), statusCode: 403, upstreamed: false)]);
        Assert.Equal(2, store.Count);
        Assert.Equal(200, Assert.Single(store.StatusCounts).Key);
        store.Add(Entry(now, id: current.Id, statusCode: 502));
        Assert.Equal(502, Assert.Single(Store().StatusCounts).Key);
        store.Delete([current.Id]);
        Assert.Empty(Store().StatusCounts);
        Assert.Equal(1, Store().Count);
    }
    [Fact]
    public void Counts_SeedExistingRowsWithoutReadingPayloads()
    {
        AuditDiskStore store = Store();
        store.AddRange([Entry(statusCode: 200), Entry(statusCode: 200), Entry(statusCode: null), Entry(statusCode: 401, upstreamed: false)]);
        using (var connection = new SqliteConnection($"Data Source={_dbPath}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE AuditCounts; UPDATE AuditEntries SET HeadersJson = 'unreadable';";
            command.ExecuteNonQuery();
        }
        AuditDiskStore reopened = Store();
        Assert.Equal(4, reopened.Count);
        Assert.Equal(2, reopened.StatusCounts[200]);
        Assert.NotNull(reopened.Latest());
        Assert.Equal(4, reopened.MetricsSeed().Count);
        Assert.Single(reopened.ReadPage(new AuditPageQuery(0, 1, string.Empty, [], [])).Rows);
    }
    private static AuditEntry Entry(
        DateTimeOffset? timestamp = null,
        string path = "/api",
        Guid? id = null,
        int? statusCode = null,
        bool upstreamed = true) =>
        new()
        {
            Id = id ?? Guid.NewGuid(),
            Timestamp = timestamp ?? DateTimeOffset.UtcNow,
            Scheme = "https",
            Host = null,
            Path = path,
            Method = "GET",
            StatusCode = statusCode,
            Upstreamed = upstreamed
        };
}
