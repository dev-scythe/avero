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
            CREATE TABLE IF NOT EXISTS LibraryFolders (Path TEXT PRIMARY KEY COLLATE NOCASE, LastScannedUtc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS Tracks (
                FilePath TEXT PRIMARY KEY COLLATE NOCASE, RootFolder TEXT NOT NULL COLLATE NOCASE,
                Title TEXT NOT NULL, Artist TEXT NOT NULL, Album TEXT NOT NULL, FileName TEXT NOT NULL,
                Format TEXT NOT NULL, FileSize INTEGER NOT NULL, LastWriteUtcTicks INTEGER NOT NULL,
                DurationSeconds INTEGER NOT NULL, TrackNumber INTEGER NOT NULL, Year INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Artist ON Tracks(Artist);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Album ON Tracks(Album);
            CREATE INDEX IF NOT EXISTS IX_Tracks_RootFolder ON Tracks(RootFolder);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<List<TrackItem>> LoadTracksAsync(CancellationToken cancellationToken = default)
    {
        var tracks = new List<TrackItem>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Title,Artist,Album,FileName,Format,FilePath,FileSize,LastWriteUtcTicks,DurationSeconds,TrackNumber,Year FROM Tracks ORDER BY Title COLLATE NOCASE;";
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
        return tracks;
    }

    public async Task SaveFolderScanAsync(string rootFolder, IReadOnlyCollection<TrackItem> tracks, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var upsert = connection.CreateCommand();
        upsert.Transaction = (SqliteTransaction)transaction;
        upsert.CommandText = """
            INSERT INTO Tracks(FilePath,RootFolder,Title,Artist,Album,FileName,Format,FileSize,LastWriteUtcTicks,DurationSeconds,TrackNumber,Year)
            VALUES($path,$root,$title,$artist,$album,$file,$format,$size,$ticks,$duration,$track,$year)
            ON CONFLICT(FilePath) DO UPDATE SET RootFolder=excluded.RootFolder,Title=excluded.Title,Artist=excluded.Artist,Album=excluded.Album,
            FileName=excluded.FileName,Format=excluded.Format,FileSize=excluded.FileSize,LastWriteUtcTicks=excluded.LastWriteUtcTicks,
            DurationSeconds=excluded.DurationSeconds,TrackNumber=excluded.TrackNumber,Year=excluded.Year;
            """;
        var names = new[] { "$path","$root","$title","$artist","$album","$file","$format","$size","$ticks","$duration","$track","$year" };
        foreach (var name in names) upsert.Parameters.Add(name, name is "$size" or "$ticks" or "$duration" or "$track" or "$year" ? SqliteType.Integer : SqliteType.Text);
        foreach (var track in tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = new object[] { track.FilePath,rootFolder,track.Title,track.Artist,track.Album,track.FileName,track.Format,track.FileSize,track.LastWriteUtcTicks,track.DurationSeconds,track.TrackNumber,track.Year };
            for (var i=0;i<names.Length;i++) upsert.Parameters[i].Value=values[i];
            await upsert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var folder = connection.CreateCommand();
        folder.Transaction = (SqliteTransaction)transaction;
        folder.CommandText = "INSERT INTO LibraryFolders(Path,LastScannedUtc) VALUES($path,$date) ON CONFLICT(Path) DO UPDATE SET LastScannedUtc=excluded.LastScannedUtc;";
        folder.Parameters.AddWithValue("$path",rootFolder);
        folder.Parameters.AddWithValue("$date",DateTimeOffset.UtcNow.ToString("O"));
        await folder.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}