Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Threading
Imports System.Threading.Tasks
Imports FerrumKix.Models

Namespace Services

    ''' <summary>Konvertiert lokale Titel mit den vom System bereitgestellten FFmpeg-Werkzeugen.
    ''' FFmpeg bleibt absichtlich ausserhalb des AppImage: Distributionen pflegen damit ihre
    ''' Codec-Auswahl und Sicherheitsupdates selbst, genau wie bei libmpv.</summary>
    Public NotInheritable Class AudioConversionService
        Private Sub New()
        End Sub

        Public Enum OutputFormat
            Mp3
            Flac
            Ogg
        End Enum

        ''' <summary>Entspricht den vertrauten Batch-Konvertierungsmodi: Quelle, gesamte Auswahl
        ''' oder jeweils ein Ordner. Ein CUE beschreibt dabei das neu erzeugte Gesamtwerk.</summary>
        Public Enum ConversionMode
            OneResultPerSource
            AllSourcesOneResult
            AllSourcesOneResultWithCue
            OneResultPerFolder
            OneResultPerFolderWithCue
        End Enum

        Public NotInheritable Class Request
            Public Property Tracks As IReadOnlyList(Of Track)
            Public Property OutputDirectory As String = String.Empty
            Public Property Format As OutputFormat = OutputFormat.Mp3
            Public Property BitrateKbps As Integer = 192
            Public Property VariableBitrate As Boolean
            Public Property Mode As ConversionMode = ConversionMode.OneResultPerSource
            Public Property SplitExistingCue As Boolean
            ''' <summary>Die Oberfläche kann bei reinen CD-Rips den bereits aufgelösten
            ''' Album-Unterordner als Ausgabe zeigen und bearbeiten. Dann darf der Dienst das
            ''' Muster nicht ein zweites Mal anfügen.</summary>
            Public Property OutputDirectoryIncludesCdSubfolder As Boolean
            Public Property OverwriteExisting As Boolean
            ''' <summary>Status je Ursprungszeile fuer die Warteschlange der Oberfläche. -1 steht
            ''' fuer einen Sammellauf, dessen Ergebnis mehrere Zeilen umfasst.</summary>
            Public Property ItemProgress As Action(Of Integer, String)
            ''' <summary>Die Dateien, die der Lauf fertig geschrieben hat, in der Reihenfolge des
            ''' Laufs. Auch nach einem Abbruch oder Fehler steht hier, was bis dahin fertig war - die
            ''' Oberflaeche nimmt sie in die Wiedergabeliste auf.</summary>
            Public ReadOnly Property CreatedFiles As New List(Of String)()
        End Class

        Public Shared Function IsFfmpegAvailable() As Boolean
            Return CanStart(ResolveTool("ffmpeg"), "-version")
        End Function

        ''' <summary>Der Aufruf fuer ein Hilfsprogramm: erst das des Systems, dann das mitgelieferte.
        '''
        ''' <para>Dieselbe Reihenfolge wie bei libmpv (MpvInterop): ein vom Paketverwalter
        ''' gepflegtes FFmpeg bekommt Sicherheitsaktualisierungen und kennt die Codecs des Systems.
        ''' AppImage und portables Linux-ZIP bringen FFmpeg und cdparanoia unter
        ''' runtimes/&lt;rid&gt;/native/bin als Rueckfall mit, fuer Systeme ohne sie.</para></summary>
        Friend Shared Function ResolveTool(name As String) As String
            If IsOnPath(name) Then Return name
            Dim rid = MpvInterop.GetCurrentRuntimeIdentifier()
            If String.IsNullOrEmpty(rid) Then Return name
            Dim fileName = If(OperatingSystem.IsWindows(), name & ".exe", name)
            Dim bundled = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", "bin", fileName)
            Return If(File.Exists(bundled), bundled, name)
        End Function

        Private Shared Function IsOnPath(name As String) As Boolean
            Dim pathValue = Environment.GetEnvironmentVariable("PATH")
            If String.IsNullOrEmpty(pathValue) Then Return False
            Dim candidates = If(OperatingSystem.IsWindows(), {name & ".exe", name}, {name})
            For Each folder In pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                For Each candidate In candidates
                    Try
                        If File.Exists(Path.Combine(folder, candidate)) Then Return True
                    Catch
                        ' Ein unbrauchbarer PATH-Eintrag ist kein Grund, die Suche aufzugeben.
                    End Try
                Next
            Next
            Return False
        End Function

        Public Shared Function IsCdParanoiaAvailable() As Boolean
            Return CanStart(ResolveTool("cdparanoia"), "--version")
        End Function

        Public Shared Async Function ConvertAsync(request As Request, progress As IProgress(Of String), cancellationToken As CancellationToken) As Task
            If request Is Nothing OrElse request.Tracks Is Nothing OrElse request.Tracks.Count = 0 Then Throw New ArgumentException(LocalizationService.T("Keine Titel zum Konvertieren ausgewählt."))
            If String.IsNullOrWhiteSpace(request.OutputDirectory) Then Throw New ArgumentException(LocalizationService.T("Kein Zielordner gewählt."))
            If Not IsFfmpegAvailable() Then Throw New InvalidOperationException(LocalizationService.T("FFmpeg wurde nicht gefunden. Bitte installiere das Paket 'ffmpeg'."))
            ' Vor dem ersten Schreiben: ein Ziel, das zugleich Quelle ist, waere danach verloren.
            Dim conflict = FindSourceConflict(request)
            If conflict.Length > 0 Then Throw New InvalidOperationException(SourceConflictMessage(conflict))
            Directory.CreateDirectory(request.OutputDirectory)

            Dim tracks = OrderedTracks(request)
            ' Alle Namen stehen vor dem Lauf fest. So sieht ein Titel, dass ein frueherer desselben
            ' Laufs denselben Namen traegt, und bekommt eine Nummer, statt ihn zu ueberschreiben.
            Dim targets = PlanTargets(request, tracks, request.OverwriteExisting)
            Select Case request.Mode
                Case ConversionMode.AllSourcesOneResult, ConversionMode.AllSourcesOneResultWithCue
                    progress?.Report(LocalizationService.T("Titel werden zusammengeführt …"))
                    request.ItemProgress?.Invoke(0, LocalizationService.T("Wird zusammengeführt"))
                    Await ConvertMergedAsync(tracks, targets(0), request, cancellationToken)
                    For index = 0 To tracks.Count - 1 : request.ItemProgress?.Invoke(index, LocalizationService.T("Fertig")) : Next
                    Return
                Case ConversionMode.OneResultPerFolder, ConversionMode.OneResultPerFolderWithCue
                    Dim folders = GroupByFolder(tracks)
                    For index = 0 To folders.Count - 1
                        progress?.Report(LocalizationService.Format("Konvertiere Ordner {0} von {1} …", index + 1, folders.Count))
                        Dim firstIndex = tracks.IndexOf(folders(index).First())
                        request.ItemProgress?.Invoke(firstIndex, LocalizationService.T("Wird zusammengeführt"))
                        Await ConvertMergedAsync(folders(index).ToList(), targets(index), request, cancellationToken)
                        For Each track In folders(index) : request.ItemProgress?.Invoke(tracks.IndexOf(track), LocalizationService.T("Fertig")) : Next
                    Next
                    Return
            End Select

            Dim splitCue = CueToSplit(request, tracks)
            If splitCue IsNot Nothing Then
                Await ConvertCueAsync(tracks(0), splitCue, targets, request, progress, cancellationToken)
                Return
            End If

            ' Das Titelbild einmal fuer den ganzen Lauf. Alle Titel einer CD teilen es sich.
            Dim coverFile = Await FetchCoverAsync(
                tracks.Select(Function(track) track.RemoteCoverUrl).FirstOrDefault(Function(url) Not String.IsNullOrWhiteSpace(url)),
                cancellationToken)
            ' Wie viele Stellen die aufgefuellte Nummer bekommt, richtet sich nach der Laenge des
            ' ALBUMS und nicht nach der des ganzen Laufs: wer zwei Alben auf einmal umwandelt,
            ' bekaeme sonst im zehnteiligen die Stellenzahl des hundertteiligen. Das Album ist
            ' dabei der Ordner - so gruppiert der Konverter auch sonst, siehe OneResultPerFolder.
            Dim lengths = AlbumLengths(tracks)
            Try
                For index = 0 To tracks.Count - 1
                    cancellationToken.ThrowIfCancellationRequested()
                    Dim track = tracks(index)
                    progress?.Report(LocalizationService.Format("Konvertiere {0} von {1}: {2}", index + 1, tracks.Count, track.ShortTitle))
                    request.ItemProgress?.Invoke(index, LocalizationService.T("Konvertiert"))
                    Dim albumLength As Integer
                    lengths.TryGetValue(track.FolderPath, albumLength)
                    Dim input = Await GetInputAsync(track, request.OutputDirectory, cancellationToken)
                    Try
                        Directory.CreateDirectory(Path.GetDirectoryName(targets(index)))
                        ' Bei einer Audio-CD traegt die Zwischendatei keine Kennzeichen; sie kommen
                        ' aus dem Titel, den die Erkennung gefuellt hat - Titelbild inbegriffen.
                        ' Ein CUE-Titel ist ein Bereich der Albumdatei und wird als eigene Datei
                        ' herausgeschnitten. Das Ende fehlt beim letzten: er laeuft bis zum Dateiende.
                        Dim startSeconds As Double? = If(track.IsCueTrack, track.StartSeconds, CType(Nothing, Double?))
                        Dim endSeconds As Double? = If(track.IsCueTrack AndAlso track.EndSeconds > track.StartSeconds, track.EndSeconds, CType(Nothing, Double?))
                        Dim target = Await WriteThenPublishAsync(targets(index), request.OverwriteExisting,
                            Async Function(temporary)
                                Await RunFfmpegAsync(input, temporary, request, startSeconds, endSeconds, cancellationToken, tags:=track, coverFile:=coverFile, totalTracks:=albumLength)
                                ' Der MP3-Schreiber ist die einzige Stelle, die die ID3v2-Regeln vollstaendig
                                ' kennt (aufgefuellte TRCK-Nummer, Album-Sortierung, alte Tags entfernen).
                                ' Beim Rippen wird er daher nach FFmpeg nochmals angewandt - nur benennen
                                ' darf er nicht: den Namen hat oben das Muster des KONVERTERS vergeben,
                                ' und der Schreiber wuerde ihn nach dem des Taggens wieder umbenennen.
                                If track.IsAudioCdTrack AndAlso request.Format = OutputFormat.Mp3 Then
                                    TagWriteService.Write(temporary, CdTagValues(track), rename:=False)
                                End If
                            End Function)
                        request.CreatedFiles.Add(target)
                        request.ItemProgress?.Invoke(index, LocalizationService.T("Fertig"))
                    Finally
                        ' Nur die Zwischendatei des Rippens. Bei jedem anderen Titel ist "input" das
                        ' Original, auch wenn es im Ordner fuer Zwischendateien liegt.
                        If track.IsAudioCdTrack Then DeleteTemporaryFile(input)
                    End Try
                Next
            Finally
                DeleteTemporaryFile(coverFile)
            End Try
        End Function

        ''' <summary>Ob das Format ein eingebettetes Titelbild traegt. OGG/Vorbis kann es in
        ''' dieser Form NICHT - ffmpeg kennt fuer den Ogg-Behaelter kein "attached_pic", und der
        ''' Versuch braeche die ganze Umwandlung ab. Dort bleibt die Datei eben ohne Bild.</summary>
        Private Shared Function CanEmbedCover(format As OutputFormat) As Boolean
            Return format = OutputFormat.Mp3 OrElse format = OutputFormat.Flac
        End Function

        ''' <summary>Holt das Titelbild und legt es als Datei ab, auf die eingestellte Kantenlaenge
        ''' gebracht. EINMAL je Lauf und nicht je Titel: bei sechzehn Titeln waeren das sechzehn
        ''' gleiche Abfragen beim selben Dienst.</summary>
        Private Shared Async Function FetchCoverAsync(url As String, cancellationToken As CancellationToken) As Task(Of String)
            If String.IsNullOrWhiteSpace(url) Then Return Nothing
            Try
                Using client As New Net.Http.HttpClient()
                    client.Timeout = TimeSpan.FromSeconds(30)
                    Dim raw = Await client.GetByteArrayAsync(url, cancellationToken)
                    If raw Is Nothing OrElse raw.Length = 0 Then Return Nothing
                    Dim scaled = TagWriteService.ScaleCoverToSetting(raw)
                    ' Die Ablage heisst NICHT "file": VB unterscheidet keine Gross- und
                    ' Kleinschreibung, und ein so benannter Wert verdeckt die Klasse IO.File im
                    ' ganzen Rumpf. Dieselbe Falle wie bei "path" in CoverArtService.
                    Dim coverPath = Path.Combine(Path.GetTempPath(), $"ferrumkix-cover-{Guid.NewGuid():N}.jpg")
                    Await File.WriteAllBytesAsync(coverPath, scaled, cancellationToken)
                    Return coverPath
                End Using
            Catch ex As OperationCanceledException
                Throw
            Catch ex As Exception
                ' Kein Bild ist kein Grund, die Umwandlung zu lassen.
                DiagnosticLogService.LogAlways("Convert.Cover", ex.Message)
                Return Nothing
            End Try
        End Function

        Private Shared Sub DeleteTemporaryFile(path As String)
            If String.IsNullOrWhiteSpace(path) Then Return
            Try
                If File.Exists(path) Then File.Delete(path)
            Catch
            End Try
        End Sub

        ''' <summary>Schreibt Titel, Interpret, Album und Nummer in die Zieldatei.
        '''
        ''' <para>Nur, was wirklich dasteht: ein leeres <c>-metadata</c> loeschte den Wert, den die
        ''' Quelle vielleicht schon mitbringt. Und "Titel 07" oder "Audio-CD" sind Platzhalter und
        ''' keine Angaben - sie werden ausgelassen, damit eine nicht erkannte CD keine falschen
        ''' Kennzeichen bekommt.</para></summary>
        Private Shared Sub AddMetadata(psi As ProcessStartInfo, track As Track, totalTracks As Integer, format As OutputFormat)
            If track Is Nothing Then Return
            Dim cdValues = If(track.IsAudioCdTrack, CdTagValues(track), Nothing)
            Add(psi, "title", track.Title, track.IsAudioCdTrack)
            Add(psi, "artist", track.Artist, False)
            Add(psi, "album", track.Album, track.IsAudioCdTrack)
            Add(psi, "album_artist", If(cdValues Is Nothing, track.AlbumArtist, cdValues.AlbumArtist), False)
            If track.TrackNumber > 0 Then
                ' Die Nummer geht durch dieselbe Stelle wie im Tag-Editor. Vorher war das
                ' Auffuellen dem CD-Rip vorbehalten, und eine umgewandelte Datei kam mit "7"
                ' heraus, obwohl in der Quelle "07" stand - die Einstellung galt also nur
                ' manchmal. Die CD kennt ihre Titelzahl aus der TOC, sonst zaehlt das Album.
                Dim number = TagWriteService.FormatTrackNumber(track.TrackNumber, If(cdValues Is Nothing, totalTracks, cdValues.TotalTracks))
                psi.ArgumentList.Add("-metadata") : psi.ArgumentList.Add("track=" & number)
            End If
            If track.Year > 0 Then
                psi.ArgumentList.Add("-metadata") : psi.ArgumentList.Add("date=" & track.Year.ToString(CultureInfo.InvariantCulture))
            End If
            If Not String.IsNullOrWhiteSpace(track.Genre) Then
                psi.ArgumentList.Add("-metadata") : psi.ArgumentList.Add("genre=" & track.Genre.Trim())
            End If
            If cdValues IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(cdValues.AlbumSortOrder) Then
                psi.ArgumentList.Add("-metadata") : psi.ArgumentList.Add(AlbumSortKey(format) & "=" & cdValues.AlbumSortOrder)
            End If
        End Sub

        ''' <summary>Der Name, unter dem FFmpeg die Album-Sortierung in das Zielformat schreibt.
        ''' Fuer ID3v2 kennt FFmpeg nur "album-sort" als Namen des Rahmens TSOA; "albumsort"
        ''' landete als eigener TXXX-Rahmen, den kein Player als Sortierung liest. In Vorbis
        ''' Comments heisst das Feld ALBUMSORT.</summary>
        Private Shared Function AlbumSortKey(format As OutputFormat) As String
            Return If(format = OutputFormat.Mp3, "album-sort", "ALBUMSORT")
        End Function

        Private Shared Sub Add(psi As ProcessStartInfo, name As String, value As String, guardPlaceholder As Boolean)
            If String.IsNullOrWhiteSpace(value) Then Return
            If guardPlaceholder AndAlso IsCdPlaceholder(value) Then Return
            psi.ArgumentList.Add("-metadata") : psi.ArgumentList.Add(name & "=" & value.Trim())
        End Sub

        ''' <summary>Die Ersatztexte, die AudioCdService vergibt, solange nichts erkannt ist:
        ''' "Titel 07" und "Audio-CD". Sie sind bewusst NICHT uebersetzt - sie sind eine Marke und
        ''' kein Text fuer den Nutzer, und nur deshalb laesst sich hier verlaesslich erkennen, dass
        ''' nichts dasteht, was in die Kennzeichen gehoert.</summary>
        Private Shared Function IsCdPlaceholder(value As String) As Boolean
            Dim trimmed = If(value, String.Empty).Trim()
            If String.Equals(trimmed, "Audio-CD", StringComparison.Ordinal) Then Return True
            If Not trimmed.StartsWith("Titel ", StringComparison.Ordinal) Then Return False
            Dim rest = trimmed.Substring("Titel ".Length)
            Return rest.Length > 0 AndAlso rest.All(AddressOf Char.IsDigit)
        End Function

        ''' <summary>Schreibt unter einem Zwischennamen im Zielordner und setzt das Ergebnis erst an
        ''' seinen Platz, wenn es fertig ist. Bis dahin bleibt eine vorhandene Datei unveraendert, auch
        ''' bei Abbruch oder Fehler. Gibt den Pfad zurueck, unter dem die Datei wirklich liegt.</summary>
        Private Shared Async Function WriteThenPublishAsync(target As String, overwrite As Boolean, write As Func(Of String, Task)) As Task(Of String)
            ' Die Endung bleibt: FFmpeg und TagLib erkennen das Format daran.
            Dim temporary = Path.Combine(Path.GetDirectoryName(target), $".ferrumkix-{Guid.NewGuid():N}.part{Path.GetExtension(target)}")
            Try
                Await write(temporary)
                Dim published = Publish(temporary, target, overwrite)
                CoverArtService.Invalidate(published)
                Return published
            Finally
                DeleteTemporaryFile(temporary)
            End Try
        End Function

        Private Shared Function Publish(temporary As String, target As String, overwrite As Boolean) As String
            Dim candidate = target
            Do
                Try
                    File.Move(temporary, candidate, overwrite)
                    Return candidate
                Catch ex As IOException When Not overwrite AndAlso File.Exists(candidate)
                    ' Waehrend der Umwandlung ist dort eine Datei entstanden. Nach ihr wurde niemand
                    ' gefragt, also bekommt das Ergebnis den naechsten freien Namen.
                    candidate = UniquePath(Path.GetDirectoryName(target), Path.GetFileName(target))
                End Try
            Loop
        End Function

        Private Shared Async Function ConvertMergedAsync(tracks As List(Of Track), plannedTarget As String, request As Request, cancellationToken As CancellationToken) As Task
            If tracks.Any(Function(track) track.IsAudioCdTrack) Then Throw New InvalidOperationException(LocalizationService.T("Audio-CD-Titel werden einzeln gerippt. Bitte den Modus 'Eine Quelle – ein Ergebnis' wählen."))
            Dim listPath = Path.Combine(Path.GetTempPath(), $"ferrumkix-concat-{Guid.NewGuid():N}.txt")
            Try
                Dim lines = tracks.SelectMany(AddressOf ConcatLines)
                ' Der concat-Demuxer erwartet sein erstes Schlüsselwort bytegenau als "file".
                ' Ein UTF-8-BOM würde davor unsichtbar U+FEFF schreiben und FFmpeg lehnt die
                ' Liste dann mit "unknown keyword" ab.
                Await File.WriteAllLinesAsync(listPath, lines, New UTF8Encoding(encoderShouldEmitUTF8Identifier:=False), cancellationToken)
                Dim target = Await WriteThenPublishAsync(plannedTarget, request.OverwriteExisting,
                    Function(temporary) RunFfmpegAsync(listPath, temporary, request, Nothing, Nothing, cancellationToken, isConcatList:=True))
                If WritesCue(request.Mode) Then WriteCue(target, tracks, request.OverwriteExisting)
                request.CreatedFiles.Add(target)
            Finally
                Try
                    If File.Exists(listPath) Then File.Delete(listPath)
                Catch
                End Try
            End Try
        End Function

        ''' <summary>Die Zeilen eines Titels in der Liste fuer den concat-Demuxer. Ein CUE-Titel
        ''' bekommt seinen Bereich mit; sonst kaeme die ganze Albumdatei je Titel einmal hinein.</summary>
        Private Shared Iterator Function ConcatLines(track As Track) As IEnumerable(Of String)
            ' Ein Apostroph beendet die Zeichenkette; er steht deshalb ausserhalb, mit EINEM
            ' umgekehrten Schraegstrich davor. VB selbst kennt keine Maskierung damit.
            Yield "file '" & track.FilePath.Replace("'", "'\''") & "'"
            If Not track.IsCueTrack Then Return
            If track.StartSeconds > 0 Then Yield "inpoint " & track.StartSeconds.ToString("0.000", CultureInfo.InvariantCulture)
            If track.EndSeconds > track.StartSeconds Then Yield "outpoint " & track.EndSeconds.ToString("0.000", CultureInfo.InvariantCulture)
        End Function

        Private Shared Sub WriteCue(audioPath As String, tracks As List(Of Track), overwrite As Boolean)
            Dim cuePath = Path.ChangeExtension(audioPath, ".cue")
            Dim temporary = Path.Combine(Path.GetDirectoryName(cuePath), $".ferrumkix-{Guid.NewGuid():N}.part.cue")
            Try
                WriteCueSheet(temporary, audioPath, tracks)
                Publish(temporary, cuePath, overwrite)
            Finally
                DeleteTemporaryFile(temporary)
            End Try
        End Sub

        Private Shared Sub WriteCueSheet(sheetPath As String, audioPath As String, tracks As List(Of Track))
            Dim elapsed As Double = 0
            Using writer As New StreamWriter(sheetPath, append:=False, Encoding.UTF8)
                writer.WriteLine($"FILE ""{Path.GetFileName(audioPath)}"" {If(Path.GetExtension(audioPath).Equals(".flac", StringComparison.OrdinalIgnoreCase), "WAVE", "MP3")}")
                For index = 0 To tracks.Count - 1
                    Dim track = tracks(index)
                    Dim frameTotal = CInt(Math.Max(0, Math.Floor(elapsed * 75)))
                    writer.WriteLine($"  TRACK {index + 1:00} AUDIO")
                    writer.WriteLine($"    TITLE ""{track.ShortTitle.Replace("""", "'")}""")
                    If Not String.IsNullOrWhiteSpace(track.Artist) Then writer.WriteLine($"    PERFORMER ""{track.Artist.Replace("""", "'")}""")
                    writer.WriteLine($"    INDEX 01 {frameTotal \ 75 \ 60:00}:{(frameTotal \ 75) Mod 60:00}:{frameTotal Mod 75:00}")
                    elapsed += Math.Max(0, track.DurationSeconds)
                Next
            End Using
        End Sub

        ' Eine vorhandene CUE neben einer grossen FLAC/APE-Datei bedeutet das Gegenteil von
        ' "mit CUE": sie wird in physische Einzeldateien aufgeteilt.
        Private Shared Async Function ConvertCueAsync(source As Track, cuePath As String, targets As List(Of String), request As Request, progress As IProgress(Of String), cancellationToken As CancellationToken) As Task
            Dim entries = ParseCue(cuePath)
            If entries.Count = 0 Then Throw New InvalidOperationException(LocalizationService.T("Die CUE-Datei enthält keine verwertbaren INDEX-01-Einträge."))
            Dim total = entries.Count
            For index = 0 To total - 1
                cancellationToken.ThrowIfCancellationRequested()
                Dim entry = entries(index)
                Dim endSeconds As Double? = If(index + 1 < total, entries(index + 1).StartSeconds, Nothing)
                progress?.Report(LocalizationService.Format("Teile CUE {0} von {1}: {2}", index + 1, total, entry.Title))
                Dim target = Await WriteThenPublishAsync(targets(index), request.OverwriteExisting,
                    Function(temporary) RunFfmpegAsync(source.FilePath, temporary, request, entry.StartSeconds, endSeconds, cancellationToken))
                request.CreatedFiles.Add(target)
            Next
        End Function

        ''' <summary>Der Name eines aus einer CUE geschnittenen Titels. Dasselbe Muster wie bei
        ''' jeder anderen Umwandlung; Titel und Nummer kommen aus der CUE, Album und Interpret
        ''' aus der grossen Quelldatei daneben.</summary>
        Private Shared Function CueFileName(source As Track, entry As CueEntry, total As Integer, format As OutputFormat) As String
            Dim values = FileTagValues(source, total)
            values.Title = If(entry.Title, String.Empty).Trim()
            values.TrackNumber = Math.Max(0, entry.Number)
            Dim name = BuildName(values)
            If String.IsNullOrWhiteSpace(name) Then name = $"{TagWriteService.FormatTrackNumber(entry.Number, total, PadTrackNumber)} - {entry.Title}"
            Return SafeFileName(name) & ExtensionFor(format)
        End Function

        ' Der alte Pfad blieb hier bewusst nicht stehen: die Entscheidung ob zusammengeführt
        ' wird, liegt jetzt ausschliesslich im ConversionMode und ist fuer die Oberfläche lesbar.
        Private Shared Async Function UnusedLegacyPath() As Task
            Await Task.CompletedTask
        End Function

        Private Shared Async Function GetInputAsync(track As Track, outputDirectory As String, cancellationToken As CancellationToken) As Task(Of String)
            If Not track.IsAudioCdTrack Then Return track.FilePath
            If Not IsCdParanoiaAvailable() Then Throw New InvalidOperationException(LocalizationService.T("Zum Rippen einer Audio-CD fehlt 'cdparanoia'."))
            Dim device As String = Nothing, number As Integer, last As Integer
            If Not Track.TryGetAudioCdSource(track.FilePath, device, number, last) Then Throw New InvalidOperationException(LocalizationService.T("Die Audio-CD-Quelle ist ungültig."))
            Dim temporary = Path.Combine(Path.GetTempPath(), $"ferrumkix-cd-{Guid.NewGuid():N}.wav")
            Dim psi As New ProcessStartInfo(ResolveTool("cdparanoia")) With {.RedirectStandardError = True, .RedirectStandardOutput = True, .UseShellExecute = False, .CreateNoWindow = True}
            psi.ArgumentList.Add("-d") : psi.ArgumentList.Add(device) : psi.ArgumentList.Add(number.ToString(CultureInfo.InvariantCulture)) : psi.ArgumentList.Add(temporary)
            Try
                Await RunProcessAsync(psi, cancellationToken)
                Return temporary
            Catch
                DeleteTemporaryFile(temporary)
                Throw
            End Try
        End Function

        ''' <param name="tags">Die Angaben, die in die Zieldatei sollen. Nothing heisst: nehmen,
        ''' was in der Quelle steht. Bei einer Audio-CD steht dort NICHTS - CDDA kennt keine
        ''' Kennzeichen -, und ohne diesen Weg kaeme die gerippte Datei ohne Titel heraus, obwohl
        ''' die Erkennung ihn laengst ermittelt hat.</param>
        ''' <param name="coverFile">Ein Titelbild, das in die Zieldatei soll, oder Nothing.</param>
        Private Shared Async Function RunFfmpegAsync(input As String, target As String, request As Request, startSeconds As Double?, endSeconds As Double?, cancellationToken As CancellationToken, Optional isConcatList As Boolean = False, Optional tags As Track = Nothing, Optional coverFile As String = Nothing, Optional totalTracks As Integer = 0) As Task
            Dim psi As New ProcessStartInfo(ResolveTool("ffmpeg")) With {.RedirectStandardError = True, .RedirectStandardOutput = True, .UseShellExecute = False, .CreateNoWindow = True}
            psi.ArgumentList.Add("-hide_banner") : psi.ArgumentList.Add("-y")
            If isConcatList Then
                psi.ArgumentList.Add("-f") : psi.ArgumentList.Add("concat") : psi.ArgumentList.Add("-safe") : psi.ArgumentList.Add("0")
            End If
            If startSeconds.HasValue Then
                psi.ArgumentList.Add("-ss") : psi.ArgumentList.Add(startSeconds.Value.ToString("0.000", CultureInfo.InvariantCulture))
            End If
            psi.ArgumentList.Add("-i") : psi.ArgumentList.Add(input)
            ' Das Titelbild MUSS unmittelbar hier stehen. Alles zwischen zwei "-i" gilt der
            ' FOLGENDEN Eingabe - ein "-t" dazwischen wuerde nicht mehr die Ausgabe begrenzen,
            ' sondern das Bild beschneiden, und der zugeschnittene Titel waere wieder ganz lang.
            Dim withCover = CanEmbedCover(request.Format) AndAlso Not String.IsNullOrEmpty(coverFile)
            If withCover Then psi.ArgumentList.Add("-i") : psi.ArgumentList.Add(coverFile)
            If endSeconds.HasValue AndAlso startSeconds.HasValue Then
                psi.ArgumentList.Add("-t") : psi.ArgumentList.Add((endSeconds.Value - startSeconds.Value).ToString("0.000", CultureInfo.InvariantCulture))
            End If
            ' CDDA wird als WAV ausgelesen und hat ohnehin keine Tags. Die explizite Wahl macht
            ' die Einstellung dennoch wirksam und verhindert, dass ein Werkzeug Metadaten aus
            ' einer Zwischenquelle uebernimmt.
            psi.ArgumentList.Add("-map_metadata") : psi.ArgumentList.Add(If(tags IsNot Nothing AndAlso tags.IsAudioCdTrack AndAlso AppSettingsService.Current.TagRemoveOtherFields, "-1", "0")) : psi.ArgumentList.Add("-map") : psi.ArgumentList.Add("0:a:0")
            If withCover Then
                ' "attached_pic" macht aus der zweiten Eingabe ein eingebettetes Titelbild und
                ' keine abzuspielende Bildspur. Ohne diese Kennzeichnung haelt mancher Abspieler
                ' die Datei fuer ein Video. Kopiert statt neu berechnet: das Bild ist schon JPEG.
                psi.ArgumentList.Add("-map") : psi.ArgumentList.Add("1:v")
                psi.ArgumentList.Add("-c:v") : psi.ArgumentList.Add("copy")
                psi.ArgumentList.Add("-disposition:v") : psi.ArgumentList.Add("attached_pic")
                psi.ArgumentList.Add("-metadata:s:v") : psi.ArgumentList.Add("title=Album cover")
                psi.ArgumentList.Add("-metadata:s:v") : psi.ArgumentList.Add("comment=Cover (front)")
            End If
            AddMetadata(psi, tags, totalTracks, request.Format)
            If tags IsNot Nothing AndAlso tags.IsCueTrack Then
                ' Aus der Albumdatei kaemen sonst ihr eingebettetes Sheet und ihre Kapitel mit. Ein
                ' Abspieler, der beides liest, zerlegte den einzelnen Titel dann noch einmal.
                psi.ArgumentList.Add("-metadata") : psi.ArgumentList.Add("CUESHEET=")
                psi.ArgumentList.Add("-map_chapters") : psi.ArgumentList.Add("-1")
            End If
            Select Case request.Format
                Case OutputFormat.Mp3
                    psi.ArgumentList.Add("-c:a") : psi.ArgumentList.Add("libmp3lame")
                    If request.VariableBitrate Then
                        psi.ArgumentList.Add("-q:a") : psi.ArgumentList.Add(If(request.BitrateKbps >= 256, "0", If(request.BitrateKbps >= 192, "2", "4")))
                    Else
                        psi.ArgumentList.Add("-b:a") : psi.ArgumentList.Add(request.BitrateKbps.ToString(CultureInfo.InvariantCulture) & "k")
                    End If
                Case OutputFormat.Flac
                    psi.ArgumentList.Add("-c:a") : psi.ArgumentList.Add("flac") : psi.ArgumentList.Add("-compression_level") : psi.ArgumentList.Add("8")
                Case OutputFormat.Ogg
                    psi.ArgumentList.Add("-c:a") : psi.ArgumentList.Add("libvorbis") : psi.ArgumentList.Add("-q:a") : psi.ArgumentList.Add(If(request.BitrateKbps >= 256, "7", If(request.BitrateKbps >= 192, "5", "3")))
            End Select
            ' Ohne -y wartet ffmpeg bei einer vorhandenen Datei auf eine Terminalantwort. Die
            ' Entscheidung hat die Oberfläche bereits einmal für den gesamten Lauf eingeholt.
            If request.OverwriteExisting Then psi.ArgumentList.Add("-y")
            psi.ArgumentList.Add(target)
            Await RunProcessAsync(psi, cancellationToken)
        End Function

        Private Shared Async Function RunProcessAsync(psi As ProcessStartInfo, cancellationToken As CancellationToken) As Task
            Using process As New Process With {.StartInfo = psi}
                process.Start()
                Dim errorTask = process.StandardError.ReadToEndAsync()
                Dim outputTask = process.StandardOutput.ReadToEndAsync()
                Dim cancelled = False
                Try
                    Await process.WaitForExitAsync(cancellationToken)
                Catch ex As OperationCanceledException When cancellationToken.IsCancellationRequested
                    cancelled = True
                End Try
                If cancelled Then
                    ' WaitForExitAsync beendet den Kindprozess nicht selbst. Ohne Kill wuerden
                    ' FFmpeg bzw. cdparanoia nach dem UI-Abbruch im Hintergrund weiterlaufen.
                    Try
                        If Not process.HasExited Then process.Kill(entireProcessTree:=True)
                    Catch
                    End Try
                    Try
                        Await process.WaitForExitAsync()
                    Catch
                    End Try
                    Throw New OperationCanceledException(cancellationToken)
                End If
                Dim errors = Await errorTask
                Await outputTask
                If process.ExitCode <> 0 Then Throw New InvalidOperationException(If(String.IsNullOrWhiteSpace(errors), $"{psi.FileName} wurde mit Fehlercode {process.ExitCode} beendet.", errors.Trim()))
            End Using
        End Function

        Private Shared Function CanStart(command As String, argument As String) As Boolean
            Try
                Using startedProcess As Process = System.Diagnostics.Process.Start(New ProcessStartInfo(command, argument) With {.RedirectStandardOutput = True, .RedirectStandardError = True, .UseShellExecute = False, .CreateNoWindow = True})
                    Return startedProcess IsNot Nothing
                End Using
            Catch : Return False : End Try
        End Function

        Private Shared Function ExtensionFor(format As OutputFormat) As String
            Return If(format = OutputFormat.Mp3, ".mp3", If(format = OutputFormat.Flac, ".flac", ".ogg"))
        End Function

        ''' <summary>Die fuehrende Nummer im Dateinamen einer Umwandlung. Die Stellenzahl kommt
        ''' aus derselben Stelle wie die des Tags und die der Eingabefelder, damit vom selben
        ''' Album nicht der Dateiname "07" und der Tag "7" sagt. Hier stand vorher fest "00":
        ''' das fuellte auch bei ausgeschalteter Einstellung auf und blieb bei hundert Titeln
        ''' trotz eingeschalteter Einstellung zweistellig.</summary>
        Private Shared Function TrackPrefix(track As Track, totalTracks As Integer) As String
            If track.TrackNumber <= 0 Then Return String.Empty
            Return TagWriteService.FormatTrackNumber(track.TrackNumber, totalTracks, PadTrackNumber) & " - "
        End Function

        ''' <summary>Ob die Nummer im erzeugten Dateinamen aufgefuellt wird. Der Konverter hat
        ''' dafuer eine eigene Einstellung: sein Ergebnis ist eine neue Datei und nicht die
        ''' Umbenennung einer getaggten.</summary>
        Private Shared ReadOnly Property PadTrackNumber As Boolean
            Get
                Return AppSettingsService.Current.ConverterPadTrackNumberToAlbumLength
            End Get
        End Property

        ''' <summary>Das eingestellte Benennungsmuster, auf einen Titel angewandt. Es gilt fuer
        ''' jede Umwandlung - fuer die Datei aus der Liste ebenso wie fuer den CD-Rip, der bis
        ''' dahin das Muster des Taggens mitbenutzt hat. Bleibt nichts uebrig, weil alle
        ''' verwendeten Platzhalter leer sind, benennt der frueher feste Weg weiter.</summary>
        Private Shared Function OutputFileName(track As Track, format As OutputFormat, totalTracks As Integer) As String
            Dim values = If(track.IsAudioCdTrack, CdTagValues(track), FileTagValues(track, totalTracks))
            Dim name = BuildName(values)
            Return SafeFileName(If(String.IsNullOrWhiteSpace(name), $"{TrackPrefix(track, values.TotalTracks)}{track.DisplayTitle}", name)) & ExtensionFor(format)
        End Function

        ''' <summary>Das eingestellte Muster, gefuellt und von den Resten leerer Platzhalter
        ''' befreit. Fehlt einem Titel der Interpret, stuende sonst " - - " mitten im Namen.</summary>
        Private Shared Function BuildName(values As TagWriteService.Values) As String
            Dim name = TagWriteService.BuildFileName(
                AppSettingsService.NormalizeConverterFileNamePattern(AppSettingsService.Current.ConverterFileNamePattern), values, PadTrackNumber)
            While name.Contains("- -") : name = name.Replace("- -", "-") : End While
            Return name.Trim().Trim("-"c, "_"c, "."c).Trim()
        End Function

        ''' <summary>Die Kennzeichen einer Datei aus der Liste, in der Form, die das
        ''' Benennungsmuster liest. Die Titelzahl kommt vom Ordner, so wie sie auch die
        ''' aufgefuellte Nummer bestimmt.</summary>
        Private Shared Function FileTagValues(track As Track, totalTracks As Integer) As TagWriteService.Values
            Return New TagWriteService.Values With {
                .Artist = If(track.Artist, String.Empty).Trim(),
                .AlbumArtist = If(track.AlbumArtist, String.Empty).Trim(),
                .Album = If(track.Album, String.Empty).Trim(),
                .Year = Math.Max(0, track.Year),
                .Genre = If(track.Genre, String.Empty).Trim(),
                .AlbumSortOrder = If(track.AlbumSortOrder, String.Empty).Trim(),
                .DiscNumber = Math.Max(0, track.DiscNumber),
                .Title = FileTitle(track),
                .TrackNumber = Math.Max(0, track.TrackNumber),
                .TotalTracks = Math.Max(0, totalTracks)}
        End Function

        ''' <summary>Der Titel einer Datei, und wenn sie keinen traegt, ihr Name ohne Endung.
        ''' Dieselbe Aushilfe, die auch die Wiedergabeliste anzeigt: eine Datei ohne Kennzeichen
        ''' soll nach der Umwandlung nicht namenlos dastehen.</summary>
        Private Shared Function FileTitle(track As Track) As String
            Dim title = If(track.Title, String.Empty).Trim()
            If title.Length > 0 Then Return title
            Try
                Return If(Path.GetFileNameWithoutExtension(track.FilePath), String.Empty)
            Catch
                Return String.Empty
            End Try
        End Function

        ''' <summary>Der optionale Albumordner fuer CD-Rips. Trennzeichen sind erlaubt, jedes
        ''' einzelne Segment wird aber wie ein Dateiname bereinigt.</summary>
        Public Shared Function ResolveCdRipFolder(root As String, track As Track) As String
            Dim pattern = AppSettingsService.Current.CdRipSubfolderPattern
            If String.IsNullOrWhiteSpace(pattern) Then Return root
            ' Erst nach Ordnerteilen zerlegen: BuildFileName bereinigt Dateinamen und wuerde
            ' einen Schraegstrich sonst (zu Recht) entfernen, bevor er die Ordner trennen kann.
            Dim values = CdTagValues(track)
            Dim parts = pattern.Split({"/"c, "\"c}, StringSplitOptions.RemoveEmptyEntries).
                Where(Function(part) Not String.IsNullOrWhiteSpace(part)).
                Select(Function(part) SafeFileName(TagWriteService.BuildFileName(part, values, PadTrackNumber))).
                Where(Function(part) Not String.IsNullOrWhiteSpace(part))
            Return parts.Aggregate(root, Function(folder, part) Path.Combine(folder, part))
        End Function

        Private Shared Function CdTagValues(track As Track) As TagWriteService.Values
            Dim device As String = Nothing, number As Integer, lastTrack As Integer
            Track.TryGetAudioCdSource(track.FilePath, device, number, lastTrack)
            Dim artist = If(track.Artist, String.Empty).Trim()
            Dim year = Math.Max(0, track.Year)
            Return New TagWriteService.Values With {
                .Artist = artist,
                .AlbumArtist = If(AppSettingsService.Current.TagAlbumArtistFollowsArtist, artist, If(track.AlbumArtist, String.Empty).Trim()),
                .Album = If(IsCdPlaceholder(track.Album), String.Empty, If(track.Album, String.Empty).Trim()),
                .Year = year,
                .Genre = If(track.Genre, String.Empty).Trim(),
                .AlbumSortOrder = If(AppSettingsService.Current.TagAlbumSortFollowsYear AndAlso year > 0, year.ToString(CultureInfo.InvariantCulture), If(track.AlbumSortOrder, String.Empty).Trim()),
                .DiscNumber = Math.Max(0, track.DiscNumber),
                .Title = If(IsCdPlaceholder(track.Title), String.Empty, If(track.Title, String.Empty).Trim()),
                .TrackNumber = If(track.TrackNumber > 0, track.TrackNumber, number),
                .TotalTracks = Math.Max(0, lastTrack)}
        End Function

        Private Shared Function SafeFileName(value As String) As String
            Dim result = value
            For Each invalid In Path.GetInvalidFileNameChars() : result = result.Replace(invalid, "_"c) : Next
            Return If(String.IsNullOrWhiteSpace(result), "Titel", result.Trim())
        End Function

        Private Shared Function UniquePath(folder As String, fileName As String) As String
            Dim first = Path.Combine(folder, fileName), result = first, index = 2
            While File.Exists(result)
                result = NumberedPath(first, index) : index += 1
            End While
            Return result
        End Function

        Private Shared Function NumberedPath(filePath As String, number As Integer) As String
            Return Path.Combine(Path.GetDirectoryName(filePath), Path.GetFileNameWithoutExtension(filePath) & $" ({number})" & Path.GetExtension(filePath))
        End Function

        ''' <summary>Die Titel in der Reihenfolge des Laufs.</summary>
        Private Shared Function OrderedTracks(request As Request) As List(Of Track)
            Return request.Tracks.Where(Function(track) track IsNot Nothing).OrderBy(Function(track) track.DiscNumber).ThenBy(Function(track) track.TrackNumber).ThenBy(Function(track) track.FilePath, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        Private Shared Function GroupByFolder(tracks As List(Of Track)) As List(Of IGrouping(Of String, Track))
            Return tracks.GroupBy(Function(track) track.FolderPath, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        Private Shared Function AlbumLengths(tracks As List(Of Track)) As Dictionary(Of String, Integer)
            Return GroupByFolder(tracks).ToDictionary(Function(group) group.Key, Function(group) group.Count(), StringComparer.OrdinalIgnoreCase)
        End Function

        Private Shared Function WritesCue(mode As ConversionMode) As Boolean
            Return mode = ConversionMode.AllSourcesOneResultWithCue OrElse mode = ConversionMode.OneResultPerFolderWithCue
        End Function

        ''' <summary>Das Sheet, nach dem die eine ausgewaehlte Albumdatei zu zerlegen ist, oder
        ''' Nothing.</summary>
        Private Shared Function CueToSplit(request As Request, tracks As List(Of Track)) As String
            If Not request.SplitExistingCue OrElse tracks.Count <> 1 OrElse tracks(0).IsAudioCdTrack OrElse tracks(0).IsCueTrack Then Return Nothing
            Dim cue = Path.ChangeExtension(tracks(0).FilePath, ".cue")
            Return If(File.Exists(cue), cue, Nothing)
        End Function

        ''' <summary>Der Name eines zusammengefuehrten Ergebnisses: das Album, sonst der Ordner.</summary>
        Private Shared Function MergedFileName(first As Track, format As OutputFormat) As String
            Dim stem = If(Not String.IsNullOrWhiteSpace(first.Album), first.Album, If(Not String.IsNullOrWhiteSpace(first.FolderPath), Path.GetFileName(first.FolderPath), "Zusammengeführt"))
            Return SafeFileName(stem) & ExtensionFor(format)
        End Function

        ''' <summary>Die Zieldateien des Laufs, in der Reihenfolge, in der er sie schreibt. Kein Pfad
        ''' kommt zweimal vor; ohne <paramref name="overwrite"/> gibt es auch keinen davon schon.</summary>
        Private Shared Function PlanTargets(request As Request, tracks As List(Of Track), overwrite As Boolean) As List(Of String)
            Dim result As New List(Of String)()
            If tracks.Count = 0 Then Return result
            ' Ohne Ruecksicht auf Gross- und Kleinschreibung: auf einem Datentraeger, der sie nicht
            ' unterscheidet, waeren zwei solche Namen dieselbe Datei.
            Dim taken As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Dim withCue = WritesCue(request.Mode)
            Dim claim = Sub(folder As String, fileName As String)
                            Dim candidate = Path.GetFullPath(Path.Combine(folder, fileName)), first = candidate, number = 2
                            While taken.Contains(candidate) OrElse
                                  (Not overwrite AndAlso (File.Exists(candidate) OrElse (withCue AndAlso File.Exists(Path.ChangeExtension(candidate, ".cue")))))
                                candidate = NumberedPath(first, number) : number += 1
                            End While
                            taken.Add(candidate)
                            result.Add(candidate)
                        End Sub

            Select Case request.Mode
                Case ConversionMode.AllSourcesOneResult, ConversionMode.AllSourcesOneResultWithCue
                    claim(request.OutputDirectory, MergedFileName(tracks(0), request.Format))
                    Return result
                Case ConversionMode.OneResultPerFolder, ConversionMode.OneResultPerFolderWithCue
                    For Each group In GroupByFolder(tracks)
                        claim(request.OutputDirectory, MergedFileName(group.First(), request.Format))
                    Next
                    Return result
            End Select

            Dim splitCue = CueToSplit(request, tracks)
            If splitCue IsNot Nothing Then
                Dim entries = ParseCue(splitCue)
                For Each entry In entries
                    claim(request.OutputDirectory, CueFileName(tracks(0), entry, entries.Count, request.Format))
                Next
                Return result
            End If

            Dim lengths = AlbumLengths(tracks)
            For Each track In tracks
                Dim folder = If(track.IsAudioCdTrack AndAlso Not request.OutputDirectoryIncludesCdSubfolder,
                                ResolveCdRipFolder(request.OutputDirectory, track), request.OutputDirectory)
                claim(folder, OutputFileName(track, request.Format, lengths(track.FolderPath)))
            Next
            Return result
        End Function

        ''' <summary>Alles, was der Lauf unter seinen eigentlichen Namen schriebe, die CUE-Dateien
        ''' eingeschlossen.</summary>
        Private Shared Function WishedOutputs(request As Request) As List(Of String)
            If request Is Nothing OrElse request.Tracks Is Nothing OrElse String.IsNullOrWhiteSpace(request.OutputDirectory) Then Return New List(Of String)()
            Dim targets = PlanTargets(request, OrderedTracks(request), overwrite:=True)
            If WritesCue(request.Mode) Then targets.AddRange(targets.Select(Function(target) Path.ChangeExtension(target, ".cue")).ToList())
            Return targets
        End Function

        ''' <summary>Die erste Zieldatei, die zugleich eine Quelle des Auftrags ist, sonst leer.
        ''' Verglichen wird die wirkliche Datei: eine Verknuepfung oder eine andere Schreibweise fuehrt
        ''' ebenso zum Original wie derselbe Pfad. Zu den Quellen zaehlt auch das CUE-Sheet neben einer
        ''' Albumdatei.</summary>
        Public Shared Function FindSourceConflict(request As Request) As String
            Dim existing = WishedOutputs(request).Where(AddressOf File.Exists).ToList()
            If existing.Count = 0 Then Return String.Empty
            Dim identity As New FileIdentity()
            Dim sources As New HashSet(Of String)(StringComparer.Ordinal)
            For Each source In request.Tracks.Where(Function(track) track IsNot Nothing AndAlso Not track.IsAudioCdTrack).
                                              Select(Function(track) track.FilePath).Distinct(StringComparer.Ordinal)
                For Each candidate In {source, Path.ChangeExtension(source, ".cue"), source & ".cue"}
                    If File.Exists(candidate) Then sources.Add(identity.Canonical(candidate))
                Next
            Next
            Return If(existing.FirstOrDefault(Function(target) sources.Contains(identity.Canonical(target))), String.Empty)
        End Function

        Public Shared Function SourceConflictMessage(target As String) As String
            Return LocalizationService.Format("Die Zieldatei {0} gehört zu den Quellen dieses Auftrags und würde überschrieben. Bitte einen anderen Zielordner oder ein anderes Format wählen.", target)
        End Function

        ''' <summary>Prueft die Ziele vor dem Start. Die Oberfläche entscheidet danach einmal fuer den
        ''' gesamten Lauf ueber Überschreiben oder Abbruch - genannt wird deshalb genau das, was der
        ''' Lauf mit "Überschreiben" auch wirklich ersetzt.</summary>
        Public Shared Function ExistingSingleOutputPaths(request As Request) As List(Of String)
            Return WishedOutputs(request).Where(AddressOf File.Exists).ToList()
        End Function

        Private NotInheritable Class CueEntry
            Public Property Number As Integer
            Public Property Title As String = "Titel"
            Public Property StartSeconds As Double
        End Class

        Private Shared Function ParseCue(path As String) As List(Of CueEntry)
            Dim result As New List(Of CueEntry)(), current As CueEntry = Nothing
            For Each line In File.ReadLines(path)
                Dim value = line.Trim()
                If value.StartsWith("TRACK ", StringComparison.OrdinalIgnoreCase) Then
                    Dim parts = value.Split(" "c, StringSplitOptions.RemoveEmptyEntries)
                    Dim number As Integer = result.Count + 1
                    If parts.Length > 1 Then Integer.TryParse(parts(1), number)
                    current = New CueEntry With {.Number = number}
                ElseIf current IsNot Nothing AndAlso value.StartsWith("TITLE ", StringComparison.OrdinalIgnoreCase) Then
                    current.Title = value.Substring(6).Trim().Trim(""""c)
                ElseIf current IsNot Nothing AndAlso value.StartsWith("INDEX 01 ", StringComparison.OrdinalIgnoreCase) Then
                    Dim time = value.Substring(9).Trim().Split(" "c)(0).Split(":"c)
                    If time.Length = 3 Then
                        Dim minutes As Integer, seconds As Integer, frames As Integer
                        If Integer.TryParse(time(0), minutes) AndAlso Integer.TryParse(time(1), seconds) AndAlso Integer.TryParse(time(2), frames) Then
                            current.StartSeconds = minutes * 60 + seconds + frames / 75.0 : result.Add(current)
                        End If
                    End If
                End If
            Next
            Return result
        End Function
    End Class
End Namespace
