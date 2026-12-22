Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json

Namespace Services

    ''' <summary>Was der Favoritenabgleich in EINEN Zielordner geschrieben hat. Nur was hier steht,
    ''' darf er dort wieder entfernen; alles andere im Ordner gehoert jemand anderem.
    '''
    ''' <para>Je Zielordner eine Datei im Datenordner der Anwendung, eine JSON-Zeile je Eintrag. Eine
    ''' geholte Datei wird angehaengt statt alles neu zu schreiben: so ist sie auch nach einem
    ''' Absturz mitten im Lauf bekannt, ohne dass zehntausend Titel zehntausendmal geschrieben
    ''' werden. <see cref="Save"/> fasst die Datei zu Beginn und am Ende eines Laufs zusammen.</para>
    '''
    ''' <para>Zu jeder Datei stehen Groesse und Aenderungszeit, wie sie nach dem Schreiben auf dem
    ''' Datentraeger standen. Weicht eines davon ab, hat jemand die Datei veraendert, und sie gilt
    ''' nicht mehr als unsere.</para></summary>
    Friend NotInheritable Class LyrionSyncManifest

        Friend NotInheritable Class Line
            Public Property Root As String
            Public Property Path As String
            Public Property Size As Long
            Public Property Modified As Long
            ''' <summary>Der Titel war erst angefangen; uns gehoert nur die Zwischendatei.</summary>
            Public Property Started As Boolean
            ''' <summary>Die Datei lag schon vor dem ersten Abgleich hier und glich der des Servers. Das
            ''' kann ein Abgleich aus der Zeit vor der Liste gewesen sein, ebenso gut aber die eigene
            ''' Musiksammlung. Sie wird deshalb nie geloescht und nie ungefragt ersetzt.</summary>
            Public Property Adopted As Boolean
        End Class

        Private ReadOnly _root As String
        Private ReadOnly _filePath As String

        ''' <summary>Pfad unterhalb des Zielordners zu Groesse und Aenderungszeit.</summary>
        Public ReadOnly Property Files As New Dictionary(Of String, Line)(StringComparer.Ordinal)
        ''' <summary>Titel, deren Holen angefangen und nicht beendet wurde.</summary>
        Public ReadOnly Property Unfinished As New HashSet(Of String)(StringComparer.Ordinal)
        ''' <summary>Fuer diesen Ordner gab es schon eine Liste.</summary>
        Public Property Existed As Boolean

        Private Sub New(root As String)
            _root = root
            Dim hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root))).Substring(0, 16).ToLowerInvariant()
            _filePath = Path.Combine(DiagnosticLogService.AppDataDirectory, "lyrion-sync", hash & ".jsonl")
        End Sub

        Public Shared Function Load(root As String) As LyrionSyncManifest
            Dim result As New LyrionSyncManifest(root)
            If Not File.Exists(result._filePath) Then Return result
            For Each raw In File.ReadLines(result._filePath)
                Dim entry As Line = Nothing
                Try
                    entry = JsonSerializer.Deserialize(Of Line)(raw)
                Catch ex As JsonException
                    ' Eine nach einem Absturz halb geschriebene Zeile. Ihr Titel gilt als fremd.
                End Try
                If entry Is Nothing Then Continue For
                If entry.Root IsNot Nothing Then
                    result.Existed = String.Equals(entry.Root, root, StringComparison.Ordinal)
                    If Not result.Existed Then Exit For
                ElseIf String.IsNullOrEmpty(entry.Path) Then
                    Continue For
                ElseIf entry.Started Then
                    result.Unfinished.Add(entry.Path)
                Else
                    result.Unfinished.Remove(entry.Path)
                    result.Files(entry.Path) = entry
                End If
            Next
            Return result
        End Function

        ''' <summary>Ob an diesem Platz noch genau das liegt, was der Abgleich geschrieben hat. Zwei
        ''' Sekunden Spielraum, weil FAT Zeiten nur so genau fuehrt.</summary>
        Public Function IsOurs(relative As String, info As FileInfo) As Boolean
            Return IsUnchanged(relative, info) AndAlso Not Files(relative).Adopted
        End Function

        ''' <summary>Ob an diesem Platz noch die Datei liegt, die schon vor dem ersten Abgleich da war.</summary>
        Public Function IsAdopted(relative As String, info As FileInfo) As Boolean
            Return IsUnchanged(relative, info) AndAlso Files(relative).Adopted
        End Function

        Private Function IsUnchanged(relative As String, info As FileInfo) As Boolean
            Dim entry As Line = Nothing
            If Not Files.TryGetValue(relative, entry) OrElse Not info.Exists Then Return False
            Return info.Length = entry.Size AndAlso Math.Abs(UnixSeconds(info) - entry.Modified) <= 2
        End Function

        Public Sub Adopt(relative As String, info As FileInfo)
            Files(relative) = New Line With {.Path = relative, .Size = info.Length, .Modified = UnixSeconds(info), .Adopted = True}
        End Sub

        Public Sub NoteStarted(relative As String)
            If Unfinished.Add(relative) Then Append(New Line With {.Path = relative, .Started = True})
        End Sub

        Public Sub NoteFetched(relative As String, info As FileInfo)
            Files(relative) = New Line With {.Path = relative, .Size = info.Length, .Modified = UnixSeconds(info)}
            Unfinished.Remove(relative)
            Append(Files(relative))
        End Sub

        Public Sub Save()
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath))
            Dim lines As New List(Of Line) From {New Line With {.Root = _root}}
            lines.AddRange(Files.Values)
            lines.AddRange(Unfinished.Select(Function(relative) New Line With {.Path = relative, .Started = True}))
            Dim temporary = _filePath & ".tmp"
            File.WriteAllLines(temporary, lines.Select(Function(entry) JsonSerializer.Serialize(entry)))
            File.Move(temporary, _filePath, overwrite:=True)
            Existed = True
        End Sub

        Private Sub Append(entry As Line)
            File.AppendAllText(_filePath, JsonSerializer.Serialize(entry) & Environment.NewLine)
        End Sub

        Private Shared Function UnixSeconds(info As FileInfo) As Long
            Return CLng(Math.Floor((info.LastWriteTimeUtc - Date.UnixEpoch).TotalSeconds))
        End Function

    End Class

End Namespace
