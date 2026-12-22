Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Net.Http
Imports System.Security.Cryptography
Imports Avalonia.Media.Imaging
Imports SkiaSharp

Namespace Services

    ''' <summary>Besorgt das Titelbild zu einer Datei.
    '''
    ''' <para>Zwei Quellen, in dieser Reihenfolge: das in die Datei eingebettete Bild, sonst eine
    ''' Bilddatei im selben Ordner (cover.jpg, folder.jpg und die ueblichen Verwandten). Die erste
    ''' gehoert zum Titel, die zweite zum Album; wo beide da sind, gewinnt die genauere.</para>
    '''
    ''' <para>Gemerkt wird je Datei, denn ein Album mit wechselnden Bildern gibt es. Der Schluessel
    ''' fuer den Ordnerfund ist trotzdem der Ordner, damit dessen Bild nur einmal von der Platte
    ''' kommt.</para>
    '''
    ''' <para>Gemerkt werden nur die letzten Bilder, und nur so gross, wie die Anwendung sie zeigt:
    ''' entpackt belegt ein Cover aus 3000 mal 3000 Punkten 36 MB. Wer das volle Bild braucht, nimmt
    ''' <see cref="LoadFull"/>, <see cref="ReadOriginal"/> oder <see cref="ReadRemoteOriginal"/>.</para></summary>
    Public NotInheritable Class CoverArtService
        Private Sub New()
        End Sub

        ' Nebenlaeufig, weil das Laden auf einem Arbeitsfaden laeuft, waehrend die Oberflaeche liest.
        Private Shared ReadOnly TrackCovers As New RecentCovers()
        Private Shared ReadOnly FolderCovers As New RecentCovers()
        Private Shared ReadOnly ArtFiles As New ConcurrentDictionary(Of String, String)(StringComparer.Ordinal)
        ''' <summary>Die Cover gestreamter Titel, nach ihrer Adresse. Siehe <see cref="LoadRemote"/>.</summary>
        Private Shared ReadOnly RemoteCovers As New RecentCovers()
        ''' <summary>Die ausgelagerten Bilddateien gestreamter Titel, ebenfalls nach ihrer Adresse.</summary>
        Private Shared ReadOnly RemoteArtFiles As New ConcurrentDictionary(Of String, String)(StringComparer.Ordinal)
        Private Shared ReadOnly HttpClient As New HttpClient With {.Timeout = TimeSpan.FromSeconds(12)}

        ''' <summary>Die Namen, unter denen ein Albumbild neben den Titeln liegt. Reihenfolge ist
        ''' Rangfolge.</summary>
        Private Shared ReadOnly FolderCoverNames As String() = {
            "cover", "folder", "front", "album", "albumart", "albumartsmall", "thumb"
        }

        Private Shared ReadOnly FolderCoverExtensions As String() = {".jpg", ".jpeg", ".png", ".webp", ".bmp"}

        ''' <summary>Wie viele ausgelagerte Titelbilder der Zwischenspeicher behaelt. Genug fuer die
        ''' Alben einiger Abende, wenig genug, dass niemand den Ordner bemerkt.</summary>
        Private Const ArtCacheLimit As Integer = 200

        ''' <summary>Die kuerzere Kante, auf die ein Bild fuer die Anzeige entpackt wird: die breiteste
        ''' Coverspalte (476 Punkte) bei der staerksten Vergroesserung (2,5).</summary>
        Private Const DisplayEdge As Integer = 1200

        ''' <summary>Die zuletzt gebrauchten Bilder. Was herausfaellt, wird NICHT freigegeben: es kann
        ''' noch im Fenster stehen. Den Rest erledigt die Speicherbereinigung.</summary>
        Private NotInheritable Class RecentCovers
            Private Const Limit As Integer = 6
            Private ReadOnly _covers As New Dictionary(Of String, Bitmap)(StringComparer.Ordinal)
            ' Nur die Schluessel mit Bild, das zuletzt gebrauchte hinten. Ein Fehlschlag kostet nichts.
            Private ReadOnly _order As New List(Of String)()

            Public Function TryGetValue(key As String, ByRef cover As Bitmap) As Boolean
                SyncLock _covers
                    If Not _covers.TryGetValue(key, cover) Then Return False
                    If _order.Remove(key) Then _order.Add(key)
                    Return True
                End SyncLock
            End Function

            Public Sub Store(key As String, cover As Bitmap)
                SyncLock _covers
                    _covers(key) = cover
                    _order.Remove(key)
                    If cover IsNot Nothing Then _order.Add(key)
                    If _order.Count <= Limit Then Return
                    _covers.Remove(_order(0))
                    _order.RemoveAt(0)
                End SyncLock
            End Sub

            Public Sub Forget(key As String)
                SyncLock _covers
                    _covers.Remove(key)
                    _order.Remove(key)
                End SyncLock
            End Sub
        End Class

        ''' <summary>Das Bild zu einer Tondatei, oder Nothing. Laeuft ueber Platte und Decoder und
        ''' gehoert deshalb NICHT auf den Anzeigefaden.</summary>
        Public Shared Function Load(filePath As String) As Bitmap
            If String.IsNullOrWhiteSpace(filePath) Then Return Nothing

            Dim cached As Bitmap = Nothing
            If TrackCovers.TryGetValue(filePath, cached) Then Return cached

            Dim bitmap = LoadEmbedded(filePath, DisplayEdge)
            If bitmap Is Nothing Then bitmap = LoadFromFolder(filePath)

            ' Auch ein Fehlschlag wird gemerkt. Sonst sucht die Anwendung bei jedem Wechsel auf
            ' denselben Titel erneut den ganzen Ordner ab, und das kostet bei Netzlaufwerken.
            TrackCovers.Store(filePath, bitmap)
            Return bitmap
        End Function

        ''' <summary>Dasselbe Bild in voller Groesse, fuer den Tag-Bereich: der nennt sein Mass. Es wird
        ''' nicht gemerkt und gehoert dem Aufrufer, der es freigibt.</summary>
        Public Shared Function LoadFull(filePath As String) As Bitmap
            If String.IsNullOrWhiteSpace(filePath) Then Return Nothing
            Dim bitmap = LoadEmbedded(filePath, Integer.MaxValue)
            If bitmap IsNot Nothing Then Return bitmap
            Dim folder = FolderOf(filePath)
            Return If(String.IsNullOrEmpty(folder), Nothing, FindFolderCover(folder, Integer.MaxValue))
        End Function

        ''' <summary>Entpackt ein Bild so, dass seine kuerzere Kante hoechstens <paramref name="edge"/>
        ''' Punkte hat. Vergroessert wird nie.</summary>
        Private Shared Function Decode(data As Byte(), edge As Integer) As Bitmap
            Dim width = 0, height = 0
            Using copy = SKData.CreateCopy(data), codec = SKCodec.Create(copy)
                If codec IsNot Nothing Then width = codec.Info.Width : height = codec.Info.Height
            End Using
            Using stream As New MemoryStream(data)
                If Math.Min(width, height) <= edge Then Return New Bitmap(stream)
                Return If(width <= height, Bitmap.DecodeToWidth(stream, edge), Bitmap.DecodeToHeight(stream, edge))
            End Using
        End Function

        ''' <summary>Vergisst die gemerkten Bilder zu einer Datei.
        '''
        ''' <para>Nach dem Schreiben neuer Tags ist das gemerkte Bild das ALTE, und ohne dieses
        ''' Vergessen zeigte die Anwendung es weiter - ein frisch gesetztes Cover kaeme erst nach
        ''' einem Neustart an. Der Dateiname kann sich beim Taggen zudem geaendert haben,
        ''' deshalb nimmt die Methode mehrere Pfade auf einmal.</para>
        '''
        ''' <para>Freigegeben wird dabei NICHTS: das Bild kann noch unter dem Titelbild haengen.
        ''' Es aus der Liste zu nehmen genuegt, den Rest erledigt die Speicherbereinigung.</para></summary>
        Public Shared Sub Invalidate(ParamArray filePaths As String())
            For Each path In If(filePaths, Array.Empty(Of String)())
                If String.IsNullOrWhiteSpace(path) Then Continue For
                TrackCovers.Forget(path)
                Dim artFile As String = Nothing
                ArtFiles.TryRemove(path, artFile)
            Next
        End Sub

        ''' <summary>Laedt ein extern bereitgestelltes Cover fuer einen Stream. Mit
        ''' <paramref name="exportFile"/> wird es zusaetzlich als Datei abgelegt: MPRIS gibt ein
        ''' Bild als Adresse weiter und nicht als Daten, ohne diese Datei bleibt die Anzeige in
        ''' Leisten und Benachrichtigungen bei gestreamten Titeln leer. Der Aufrufer fuehrt diese
        ''' Methode auf einem Arbeitsfaden aus.</summary>
        Public Shared Function LoadRemote(url As String, exportFile As Boolean) As (Cover As Bitmap, ArtFile As String)
            If String.IsNullOrWhiteSpace(url) Then Return (Nothing, String.Empty)

            ' Gemerkt wie ein oertliches Cover: die Titel EINES Albums teilen sich dieselbe
            ' Adresse, und ohne diesen Zwischenspeicher holt jeder Titelwechsel dasselbe Bild
            ' erneut ueber das Netz - und liesse das vorige unbenutzt liegen.
            Dim cached As Bitmap = Nothing
            Dim haveCover = RemoteCovers.TryGetValue(url, cached)
            Dim cachedFile As String = Nothing
            ' Der Zwischenspeicher auf der Platte wird aufgeraeumt, die Adresse allein genuegt
            ' also nicht - die Datei muss noch liegen.
            Dim haveFile = RemoteArtFiles.TryGetValue(url, cachedFile) AndAlso File.Exists(cachedFile)
            If haveCover AndAlso (haveFile OrElse Not exportFile) Then
                Return (cached, If(haveFile, cachedFile, String.Empty))
            End If

            Dim bytes As Byte()
            Dim mimeType As String
            Try
                Using response = HttpClient.GetAsync(url).GetAwaiter().GetResult()
                    response.EnsureSuccessStatusCode()
                    ' Woher sonst das Bildformat: anders als beim eingebetteten Bild gibt es hier
                    ' keinen Tag, der es nennt.
                    mimeType = response.Content.Headers.ContentType?.MediaType
                    bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
                End Using
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Remote", $"{url}: {ex.Message}")
                ' Nur ein Fehlschlag wird NICHT gemerkt: der Server kann beim naechsten Titel
                ' wieder da sein.
                Return (Nothing, String.Empty)
            End Try

            Dim artFile = If(exportFile, WriteArtCacheFile(bytes, mimeType), String.Empty)
            If artFile.Length > 0 Then RemoteArtFiles(url) = artFile
            If haveCover Then Return (cached, artFile)

            Dim bitmap As Bitmap
            Try
                bitmap = Decode(bytes, DisplayEdge)
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Remote", $"{url}: {ex.Message}")
                Return (Nothing, artFile)
            End Try

            ' Hat ein anderer Faden dasselbe Bild zuerst abgelegt, gilt seines - das eigene wird
            ' dann gleich wieder freigegeben.
            If RemoteCovers.TryGetValue(url, cached) Then
                bitmap.Dispose()
                Return (cached, artFile)
            End If
            RemoteCovers.Store(url, bitmap)
            Return (bitmap, artFile)
        End Function

        ''' <summary>Das Cover eines gestreamten Titels so, wie es der Server liefert, samt Endung. Fuer
        ''' "Cover speichern unter", siehe <see cref="ReadOriginal"/>.</summary>
        Public Shared Function ReadRemoteOriginal(url As String) As (Data As Byte(), Extension As String)
            Try
                Dim data = HttpClient.GetByteArrayAsync(url).GetAwaiter().GetResult()
                Return (data, ExtensionForData(data))
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Remote", $"{url}: {ex.Message}")
                Return (Nothing, String.Empty)
            End Try
        End Function

        ''' <summary>Das Titelbild als DATEI, fuer MPRIS: dort geht ein Bild als Adresse hinaus und
        ''' nicht als Daten. Dieselbe Rangfolge wie <see cref="Load"/>. Steckt das Bild in der
        ''' Tondatei, wird es in den Zwischenspeicher geschrieben, benannt nach seinem Inhalt - die
        ''' Titel eines Albums tragen meist dasselbe Bild und teilen sich dann eine Datei. Liegt es
        ''' im Ordner, ist es diese Datei selbst. Leer, wenn es kein Bild gibt. Laeuft ueber die
        ''' Platte, also NICHT auf dem Anzeigefaden.</summary>
        Public Shared Function ExportArtFile(filePath As String) As String
            If String.IsNullOrWhiteSpace(filePath) Then Return String.Empty

            Dim cached As String = Nothing
            If ArtFiles.TryGetValue(filePath, cached) AndAlso (cached.Length = 0 OrElse File.Exists(cached)) Then Return cached

            Dim result = WriteEmbeddedArt(filePath)
            If result.Length = 0 Then result = FindFolderCoverFile(filePath)
            ArtFiles(filePath) = result
            Return result
        End Function

        ''' <summary>Raeumt den Zwischenspeicher der ausgelagerten Bilder auf: die zuletzt benutzten
        ''' bleiben, der Rest geht. Einmal je Start, im Hintergrund.</summary>
        Public Shared Sub PruneArtCache()
            Try
                Dim folder = ArtCacheDirectory
                If Not Directory.Exists(folder) Then Return
                Dim stale = New DirectoryInfo(folder).GetFiles().
                    OrderByDescending(Function(f) f.LastWriteTimeUtc).
                    Skip(ArtCacheLimit).
                    ToList()
                For Each entry In stale
                    entry.Delete()
                Next
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Prune", ex.Message)
            End Try
        End Sub

        ''' <summary>$XDG_CACHE_HOME/FerrumKix/covers, ersatzweise ~/.cache/FerrumKix/covers. Ein
        ''' Zwischenspeicher gehoert nicht zu den Einstellungen: wer ihn loescht, verliert nichts.</summary>
        Private Shared ReadOnly Property ArtCacheDirectory As String
            Get
                Return Path.Combine(CacheDirectoryFor("FerrumKix"), "covers")
            End Get
        End Property

        ''' <summary>Der Zwischenspeicher-Ordner der Anwendung, ohne das Unterverzeichnis. Der
        ''' Umzug von FerrumPlay benennt ihn als Ganzes um, nicht nur die Titelbilder darin.
        ''' Siehe <see cref="LegacyNameMigration"/>.</summary>
        Friend Shared Function CacheDirectoryFor(applicationName As String) As String
            Dim baseDir = Environment.GetEnvironmentVariable("XDG_CACHE_HOME")
            If String.IsNullOrWhiteSpace(baseDir) Then
                baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache")
            End If
            Return Path.Combine(baseDir, applicationName)
        End Function

        Private Shared Function LoadEmbedded(filePath As String, edge As Integer) As Bitmap
            Try
                Dim picture = ReadEmbeddedPicture(filePath)
                Return If(picture.Data Is Nothing, Nothing, Decode(picture.Data, edge))
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Embedded", $"{filePath}: {ex.Message}")
                Return Nothing
            End Try
        End Function

        ''' <summary>Das eingebettete Bild als Bytes samt Bildformat, oder (Nothing, Nothing).</summary>
        Private Shared Function ReadEmbeddedPicture(filePath As String) As (Data As Byte(), MimeType As String)
            Using file = TagLib.File.Create(filePath)
                Dim tag = file.Tag
                If tag Is Nothing OrElse tag.Pictures Is Nothing Then Return (Nothing, Nothing)

                Dim best As TagLib.IPicture = Nothing
                For Each picture In tag.Pictures
                    If picture Is Nothing OrElse picture.Data Is Nothing OrElse picture.Data.Count = 0 Then Continue For
                    ' Die Vorderseite hat Vorrang. Viele Dateien tragen ausserdem ein
                    ' Kuenstlerfoto oder die Rueckseite, und die will hier niemand sehen.
                    If picture.Type = TagLib.PictureType.FrontCover Then
                        best = picture
                        Exit For
                    End If
                    If best Is Nothing Then best = picture
                Next

                If best Is Nothing Then Return (Nothing, Nothing)
                Return (best.Data.Data, best.MimeType)
            End Using
        End Function

        ''' <summary>Das Titelbild einer Datei so, wie es vorliegt - ohne es neu zu kodieren -,
        ''' samt passender Endung: erst das eingebettete, sonst das Albumbild im Ordner. Fuer
        ''' "Cover speichern unter"; ein ueber das angezeigte Bitmap gespeichertes Bild waere
        ''' groesser und nicht mehr dasselbe. (Nothing, "") wenn es keines gibt. Liest von der
        ''' Platte, also NICHT auf dem Anzeigefaden.</summary>
        Public Shared Function ReadOriginal(filePath As String) As (Data As Byte(), Extension As String)
            If String.IsNullOrWhiteSpace(filePath) Then Return (Nothing, String.Empty)
            Try
                Dim picture = ReadEmbeddedPicture(filePath)
                If picture.Data IsNot Nothing Then Return (picture.Data, ExtensionForMimeType(picture.MimeType))
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Original", $"{filePath}: {ex.Message}")
            End Try
            Dim folderFile = FindFolderCoverFile(filePath)
            If folderFile.Length = 0 Then Return (Nothing, String.Empty)
            Try
                Return (File.ReadAllBytes(folderFile), Path.GetExtension(folderFile).ToLowerInvariant())
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Original", $"{folderFile}: {ex.Message}")
                Return (Nothing, String.Empty)
            End Try
        End Function

        ''' <summary>Die Endung zu Bilddaten, erkannt an ihren ersten Bytes. Fuer Bilder, die
        ''' nicht aus einem Tag kommen und deshalb keinen MIME-Typ mitbringen.</summary>
        Public Shared Function ExtensionForData(data As Byte()) As String
            If data Is Nothing OrElse data.Length < 12 Then Return ".jpg"
            If data(0) = &H89 AndAlso data(1) = &H50 AndAlso data(2) = &H4E AndAlso data(3) = &H47 Then Return ".png"
            If data(0) = &H47 AndAlso data(1) = &H49 AndAlso data(2) = &H46 Then Return ".gif"
            If data(0) = &H42 AndAlso data(1) = &H4D Then Return ".bmp"
            If data(0) = &H52 AndAlso data(1) = &H49 AndAlso data(2) = &H46 AndAlso data(3) = &H46 AndAlso data(8) = &H57 AndAlso data(9) = &H45 AndAlso data(10) = &H42 AndAlso data(11) = &H50 Then Return ".webp"
            Return ".jpg"
        End Function

        Private Shared Function WriteEmbeddedArt(filePath As String) As String
            Try
                Dim picture = ReadEmbeddedPicture(filePath)
                If picture.Data Is Nothing Then Return String.Empty
                Return WriteArtCacheFile(picture.Data, picture.MimeType)
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Export", $"{filePath}: {ex.Message}")
                Return String.Empty
            End Try
        End Function

        ''' <summary>Legt Bilddaten im Zwischenspeicher ab, benannt nach ihrem Inhalt - die Titel
        ''' eines Albums tragen meist dasselbe Bild und teilen sich dann eine Datei. Liefert den
        ''' Pfad, leer bei einem Fehlschlag.</summary>
        Private Shared Function WriteArtCacheFile(data As Byte(), mimeType As String) As String
            If data Is Nothing OrElse data.Length = 0 Then Return String.Empty
            Try
                Dim hash As String
                Using sha = SHA1.Create()
                    hash = Convert.ToHexString(sha.ComputeHash(data)).Substring(0, 16).ToLowerInvariant()
                End Using

                Dim folder = ArtCacheDirectory
                Directory.CreateDirectory(folder)
                Dim target = Path.Combine(folder, hash & ExtensionForMimeType(mimeType))
                If File.Exists(target) Then
                    ' Beruehren, damit das Aufraeumen die zuletzt gebrauchten stehen laesst.
                    File.SetLastWriteTimeUtc(target, Date.UtcNow)
                Else
                    Dim temporary = target & ".tmp"
                    File.WriteAllBytes(temporary, data)
                    File.Move(temporary, target, overwrite:=True)
                End If
                Return target
            Catch ex As Exception
                DiagnosticLogService.Log("CoverArt.Export", ex.Message)
                Return String.Empty
            End Try
        End Function

        Private Shared Function ExtensionForMimeType(mimeType As String) As String
            Dim text = If(mimeType, String.Empty).ToLowerInvariant()
            If text.Contains("png") Then Return ".png"
            If text.Contains("webp") Then Return ".webp"
            If text.Contains("gif") Then Return ".gif"
            If text.Contains("bmp") Then Return ".bmp"
            Return ".jpg"
        End Function

        ''' <summary>Der Parameter heisst NICHT "path". VB unterscheidet keine Gross- und
        ''' Kleinschreibung, und ein so benannter Parameter verdeckt die Klasse
        ''' <see cref="IO.Path"/> im ganzen Rumpf.</summary>
        Private Shared Function LoadFromFolder(filePath As String) As Bitmap
            Dim folder = FolderOf(filePath)
            If String.IsNullOrEmpty(folder) Then Return Nothing

            Dim cached As Bitmap = Nothing
            If FolderCovers.TryGetValue(folder, cached) Then Return cached

            Dim bitmap = FindFolderCover(folder, DisplayEdge)
            FolderCovers.Store(folder, bitmap)
            Return bitmap
        End Function

        Private Shared Function FindFolderCover(folder As String, edge As Integer) As Bitmap
            For Each candidate In FolderCoverCandidates(folder)
                Try
                    Return Decode(File.ReadAllBytes(candidate), edge)
                Catch ex As Exception
                    DiagnosticLogService.Log("CoverArt.Folder", $"{candidate}: {ex.Message}")
                End Try
            Next
            Return Nothing
        End Function

        Private Shared Function FindFolderCoverFile(filePath As String) As String
            Dim folder = FolderOf(filePath)
            If String.IsNullOrEmpty(folder) Then Return String.Empty
            Return If(FolderCoverCandidates(folder).FirstOrDefault(), String.Empty)
        End Function

        ''' <summary>Die Bilddateien im Ordner, die als Albumbild in Frage kommen, in der
        ''' Rangfolge der Namen.</summary>
        Private Shared Iterator Function FolderCoverCandidates(folder As String) As IEnumerable(Of String)
            For Each name In FolderCoverNames
                For Each extension In FolderCoverExtensions
                    Dim candidate As String
                    Try
                        candidate = Path.Combine(folder, name & extension)
                        If Not File.Exists(candidate) Then Continue For
                    Catch ex As Exception
                        DiagnosticLogService.Log("CoverArt.Folder", $"{folder}: {ex.Message}")
                        Return
                    End Try
                    Yield candidate
                Next
            Next
        End Function

        Private Shared Function FolderOf(filePath As String) As String
            Try
                Return Path.GetDirectoryName(filePath)
            Catch
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
