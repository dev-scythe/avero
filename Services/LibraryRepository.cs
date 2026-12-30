using System.IO;
using Avero.Models;
using Microsoft.Data.Sqlite;

namespace Avero.Services;

public sealed class LibraryRepository
{
    private readonly string _connectionString;

    public LibraryRepository()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Avero");
        Directory.CreateDirectory(folder);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "library.db"),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            PRAGMA temp_store=MEMORY;
            CREATE TABLE IF NOT EXISTS LibraryFolders (Path TEXT PRIMARY KEY COLLATE NOCASE, LastScannedUtc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS Tracks (
                FilePath TEXT PRIMARY KEY COLLATE NOCASE, RootFolder TEXT NOT NULL COLLATE NOCASE,
                Title TEXT NOT NULL, Artist TEXT NOT NULL, Album TEXT NOT NULL, FileName TEXT NOT NULL,
                Format TEXT NOT NULL, FileSize INTEGER NOT NULL, LastWriteUtcTicks INTEGER NOT NULL,
                DurationSeconds INTEGER NOT NULL, TrackNumber INTEGER NOT NULL, Year INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Title ON Tracks(Title COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Artist ON Tracks(Artist COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Album ON Tracks(Album COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS IX_Tracks_RootFolder ON Tracks(RootFolder);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<List<string>> LoadFolderPathsAsync(CancellationToken cancellationToken = default)
    {
        var folders = new List<string>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Path FROM LibraryFolders ORDER BY Path COLLATE NOCASE;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) folders.Add(reader.GetString(0));
        return folders;
    }

    public async Task<TrackPage> LoadTracksPageAsync(
        string search, string sortColumn, bool descending, int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        var orderBy = sortColumn switch
        {
            "Artist" => "Artist",
            "Album" => "Album",
            "Format" => "Format",
            "DurationSeconds" => "DurationSeconds",
            "FileSize" => "FileSize",
            _ => "Title"
        };
        var direction = descending ? "DESC" : "ASC";
        var offset = Math.Max(0, page) * Math.Clamp(pageSize, 1, 1000);
        var limit = Math.Clamp(pageSize, 1, 1000);
        var tracks = new List<TrackItem>();

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using (var count = connection.CreateCommand())
        {
            count.CommandText = """
                SELECT COUNT(*) FROM Tracks
                WHERE $search = '' OR Title LIKE $pattern OR Artist LIKE $pattern OR Album LIKE $pattern
                    OR FileName LIKE $pattern OR Format LIKE $pattern OR FilePath LIKE $pattern;
                """;
            count.Parameters.AddWithValue("$search", search);
            count.Parameters.AddWithValue("$pattern", $"%{search}%");
            var total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken));
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT Title,Artist,Album,FileName,Format,FilePath,FileSize,LastWriteUtcTicks,DurationSeconds,TrackNumber,Year
                FROM Tracks
                WHERE $search = '' OR Title LIKE $pattern OR Artist LIKE $pattern OR Album LIKE $pattern
                    OR FileName LIKE $pattern OR Format LIKE $pattern OR FilePath LIKE $pattern
                ORDER BY {orderBy} COLLATE NOCASE {direction}, FilePath COLLATE NOCASE
                LIMIT $limit OFFSET $offset;
                """;
            command.Parameters.AddWithValue("$search", search);
            command.Parameters.AddWithValue("$pattern", $"%{search}%");
            command.Parameters.AddWithValue("$limit", limit);
            command.Parameters.AddWithValue("$offset", offset);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                tracks.Add(new TrackItem {
                    Title=reader.GetString(0), Artist=reader.GetString(1), Album=reader.GetString(2),
                    FileName=reader.GetString(3), Format=reader.GetString(4), FilePath=reader.GetString(5),
                    FileSize=reader.GetInt64(6), LastWriteUtcTicks=reader.GetInt64(7), DurationSeconds=reader.GetInt32(8),
                    TrackNumber=(uint)reader.GetInt64(9), Year=(uint)reader.GetInt64(10)
                });
            }
            return new TrackPage(tracks, total);
        }
    }

    public async Task ReplaceFolderScanAsync(
        string rootFolder, IReadOnlyCollection<TrackItem> tracks, bool preserveUnseenFiles,
        CancellationToken cancellationToken = default)
    {
        var normalizedRoot = Path.GetFullPath(rootFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // If the scan encountered inaccessible files, keep their previous records rather than
        // treating them as deleted. Successful scans can safely remove stale entries for this root.
        if (!preserveUnseenFiles)
        {
            await using var remove = connection.CreateCommand();
            remove.Transaction = (SqliteTransaction)transaction;
            remove.CommandText = "DELETE FROM Tracks WHERE RootFolder = $root;";
            remove.Parameters.AddWithValue("$root", normalizedRoot);
            await remove.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = (SqliteTransaction)transaction;
            upsert.CommandText = """
                INSERT INTO Tracks(FilePath,RootFolder,Title,Artist,Album,FileName,Format,FileSize,LastWriteUtcTicks,DurationSeconds,TrackNumber,Year)
                VALUES($path,$root,$title,$artist,$album,$file,$format,$size,$ticks,$duration,$track,$year)
                ON CONFLICT(FilePath) DO UPDATE SET RootFolder=excluded.RootFolder,Title=excluded.Title,Artist=excluded.Artist,
                Album=excluded.Album,FileName=excluded.FileName,Format=excluded.Format,FileSize=excluded.FileSize,
                LastWriteUtcTicks=excluded.LastWriteUtcTicks,DurationSeconds=excluded.DurationSeconds,
                TrackNumber=excluded.TrackNumber,Year=excluded.Year;
                """;
            var names = new[] { "$path","$root","$title","$artist","$album","$file","$format","$size","$ticks","$duration","$track","$year" };
            foreach (var name in names)
                upsert.Parameters.Add(name, name is "$size" or "$ticks" or "$duration" or "$track" or "$year" ? SqliteType.Integer : SqliteType.Text);
            foreach (var track in tracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var values = new object[] { track.FilePath,normalizedRoot,track.Title,track.Artist,track.Album,track.FileName,track.Format,
                    track.FileSize,track.LastWriteUtcTicks,track.DurationSeconds,track.TrackNumber,track.Year };
                for (var i=0;i<names.Length;i++) upsert.Parameters[i].Value=values[i];
                await upsert.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await using (var folder = connection.CreateCommand())
        {
            folder.Transaction = (SqliteTransaction)transaction;
            folder.CommandText = """
                INSERT INTO LibraryFolders(Path,LastScannedUtc) VALUES($path,$date)
                ON CONFLICT(Path) DO UPDATE SET LastScannedUtc=excluded.LastScannedUtc;
                """;
            folder.Parameters.AddWithValue("$path",normalizedRoot);
            folder.Parameters.AddWithValue("$date",DateTimeOffset.UtcNow.ToString("O"));
            await folder.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }
}

public sealed record TrackPage(IReadOnlyList<TrackItem> Tracks, int TotalCount);