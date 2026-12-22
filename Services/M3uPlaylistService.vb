Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Text
Imports FerrumKix.Models

Namespace Services

    ''' <summary>Schreibt einfache, portable M3U8-Dateien. Der eigene Kommentar bleibt fuer
    ''' andere Player unsichtbar, bewahrt aber das Sync-Ziel einer Liste.</summary>
    Public NotInheritable Class M3uPlaylistService
        Private Sub New()
        End Sub

        Private Const SyncTargetPrefix As String = "#FERRUMKIX-SYNC-TARGET:"

        Public Shared Sub Save(filePath As String, tracks As IEnumerable(Of Track), syncTarget As String)
            If String.IsNullOrWhiteSpace(filePath) Then Throw New ArgumentException(NameOf(filePath))
            Dim root = Path.GetDirectoryName(Path.GetFullPath(filePath))
            Dim lines As New List(Of String) From {"#EXTM3U"}
            If Not String.IsNullOrWhiteSpace(syncTarget) Then lines.Add(SyncTargetPrefix & syncTarget.Trim())
            For Each track In tracks.Where(Function(entry) entry IsNot Nothing AndAlso Not entry.IsAudioCdTrack)
                Dim duration = Math.Max(-1, CInt(Math.Round(track.DurationSeconds)))
                lines.Add($"#EXTINF:{duration},{track.Artist} - {track.Title}")
                Dim entry = track.FilePath
                If Path.IsPathRooted(entry) Then entry = Path.GetRelativePath(root, entry)
                ' Eine Zeile mit "#" am Anfang ist ein Kommentar, und Leerraum davor faellt beim Lesen weg.
                If entry.StartsWith("#"c) OrElse entry.StartsWith(" "c) Then entry = "." & Path.DirectorySeparatorChar & entry
                lines.Add(entry)
            Next
            ReplaceWith(filePath, lines)
        End Sub

        ''' <summary>Schreibt daneben und setzt die Liste erst an ihren Platz, wenn sie vollstaendig auf
        ''' dem Datentraeger liegt. Ein voller Datentraeger kostet so nicht die alte Liste. Eine
        ''' Verknuepfung bleibt eine, ersetzt wird ihr Ziel, und dessen Zugriffsrechte gelten weiter.</summary>
        Private Shared Sub ReplaceWith(filePath As String, lines As List(Of String))
            Dim encoding As New UTF8Encoding(encoderShouldEmitUTF8Identifier:=False)
            Dim target = If(FileIdentity.LinkTargetOf(filePath) Is Nothing, Path.GetFullPath(filePath), File.ResolveLinkTarget(filePath, returnFinalTarget:=True).FullName)
            Dim existed = File.Exists(target)
            ' Ersetzen koennte auch, wer die Datei selbst nicht aendern darf. Ein Schreibschutz gilt.
            If existed Then
                Using New FileStream(target, FileMode.Open, FileAccess.Write, FileShare.ReadWrite Or FileShare.Delete)
                End Using
            End If
            Dim temporary = Path.Combine(Path.GetDirectoryName(target), $".ferrumkix-{Guid.NewGuid():N}.part")
            Try
                ' Die Kopie bringt die Zugriffsrechte mit, ihr Inhalt wird gleich ersetzt.
                If existed Then File.Copy(target, temporary)
                File.WriteAllLines(temporary, lines, encoding)
                Using written As New FileStream(temporary, FileMode.Open, FileAccess.Write)
                    written.Flush(flushToDisk:=True)
                End Using
                TagWriteService.PutInPlace(temporary, target)
            Catch ex As UnauthorizedAccessException When existed AndAlso Not File.Exists(temporary)
                ' In diesem Ordner darf nichts Neues entstehen, die Liste selbst ist aber beschreibbar.
                File.WriteAllLines(target, lines, encoding)
            Catch
                ' Fehlt die alte Liste, ist die Zwischendatei die einzige Fassung, siehe PutInPlace.
                If Not existed OrElse File.Exists(target) Then File.Delete(temporary)
                Throw
            End Try
        End Sub

        ''' <summary>Die Eintraege als volle Pfade. Eine Wiedergabeliste IN der Liste wird uebergangen:
        ''' nennt sie sich selbst oder im Kreis eine andere, naehme das Laden kein Ende.</summary>
        Public Shared Function Load(filePath As String, ByRef syncTarget As String) As List(Of String)
            syncTarget = String.Empty
            Dim root = Path.GetDirectoryName(Path.GetFullPath(filePath))
            Dim result As New List(Of String)()
            For Each raw In File.ReadLines(filePath)
                Dim line = raw.Trim()
                If line.StartsWith(SyncTargetPrefix, StringComparison.OrdinalIgnoreCase) Then
                    syncTarget = line.Substring(SyncTargetPrefix.Length).Trim()
                ElseIf line.Length > 0 AndAlso Not line.StartsWith("#", StringComparison.Ordinal) AndAlso Not IsPlaylist(line) Then
                    result.Add(If(Path.IsPathRooted(line), line, Path.GetFullPath(Path.Combine(root, line))))
                End If
            Next
            Return result
        End Function

        Public Shared Function IsPlaylist(filePath As String) As Boolean
            Dim extension = Path.GetExtension(If(filePath, String.Empty))
            Return String.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase)
        End Function
    End Class
End Namespace
