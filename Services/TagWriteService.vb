Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Globalization
Imports System.Linq
Imports SkiaSharp

Namespace Services

    ''' <summary>Schreibt den bewusst kleinen, albumorientierten Tag-Bestand von FerrumKix.
    '''
    ''' <para>Je Format genau EIN Tag, und zwar der, den die Player dieses Formats lesen: ID3v2 in
    ''' MP3, Vorbis Comments in FLAC, Ogg Vorbis und Opus, die iTunes-Atome in M4A. Die Felder
    ''' sind ueberall dieselben; nur wo sie liegen, unterscheidet sich.</para>
    '''
    ''' <para>Was nicht in <see cref="WritableExtensions"/> steht, fasst diese Klasse nicht an.
    ''' WAV und rohes AAC haben keinen Tag, den Player verlaesslich lesen - dort ein Kennzeichen
    ''' hineinzuschreiben saehe nach Erfolg aus und kaeme nirgends an.</para></summary>
    Public NotInheritable Class TagWriteService
        Private Sub New()
        End Sub

        ''' <summary>Die Endungen, deren Tags der Tag-Editor schreiben kann.</summary>
        Public Shared ReadOnly WritableExtensions As String() = {".mp3", ".flac", ".ogg", ".oga", ".opus", ".m4a", ".m4b"}

        ''' <summary>Ob sich die Tags dieser Datei schreiben lassen. Entschieden wird allein an der
        ''' Endung: dieselbe Antwort braucht das Kontextmenue, bevor irgendetwas gelesen ist.</summary>
        Public Shared Function CanWrite(filePath As String) As Boolean
            If String.IsNullOrWhiteSpace(filePath) Then Return False
            Dim extension As String
            Try
                extension = Path.GetExtension(filePath)
            Catch
                Return False
            End Try
            Return WritableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)
        End Function

        Public NotInheritable Class Values
            Public Property Artist As String = String.Empty
            Public Property AlbumArtist As String = String.Empty
            Public Property Album As String = String.Empty
            Public Property Year As Integer
            Public Property Genre As String = String.Empty
            Public Property AlbumSortOrder As String = String.Empty
            Public Property DiscNumber As Integer
            Public Property Title As String = String.Empty
            Public Property TrackNumber As Integer
            Public Property TotalTracks As Integer
            Public Property CoverSource As Byte()
        End Class

        ''' <summary>Schreibt die Kennzeichen und benennt die Datei nach dem Muster des Taggens
        ''' um. <paramref name="rename"/> schaltet das Umbenennen ab: der Konverter hat seinen
        ''' Namen aus seinem EIGENEN Muster schon vergeben, und das Muster des Taggens duerfte
        ''' ihn sonst gleich wieder ueberschreiben.</summary>
        Public Shared Function Write(filePath As String, values As Values, Optional rename As Boolean = True) As String
            If Not CanWrite(filePath) Then Throw New ArgumentException(LocalizationService.T("Dieses Dateiformat kann nicht getaggt werden."))
            If values Is Nothing Then Throw New ArgumentNullException(NameOf(values))
            ReplaceWithTagged(filePath, Sub(temporary) WriteTags(temporary, values))
            Dim target = If(rename, RenameForTags(filePath, values), filePath)
            ' Die Datei hat jetzt ein anderes Bild - und moeglicherweise einen anderen Namen. Beide
            ' Pfade muessen aus dem Zwischenspeicher, sonst zeigt die Anwendung weiter das alte
            ' Cover samt seinem alten Mass.
            CoverArtService.Invalidate(filePath, target)
            Return target
        End Function

        ''' <summary>Taggt eine Kopie im selben Ordner und setzt sie erst an den Platz der Datei, wenn
        ''' sie vollstaendig auf dem Datentraeger liegt und sich wieder lesen laesst. TagLib schreibt
        ''' sonst in die Datei selbst und verschiebt dabei den Ton: ein voller Datentraeger oder ein
        ''' abgezogenes Laufwerk hinterliesse eine zerstoerte Datei.
        '''
        ''' <para>Eine Verknuepfung bleibt eine, ersetzt wird ihr Ziel. Ein Player, der die Datei offen
        ''' hat, liest die alte Fassung zu Ende.</para></summary>
        Private Shared Sub ReplaceWithTagged(filePath As String, write As Action(Of String))
            Dim original = If(File.ResolveLinkTarget(filePath, returnFinalTarget:=True)?.FullName, Path.GetFullPath(filePath))
            ' Ersetzen koennte auch, wer die Datei selbst nicht aendern darf. Ein Schreibschutz gilt.
            Using New FileStream(original, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite Or FileShare.Delete)
            End Using
            ' Die Endung bleibt: TagLib erkennt das Format daran.
            Dim temporary = Path.Combine(Path.GetDirectoryName(original), $".ferrumkix-{Guid.NewGuid():N}.part{Path.GetExtension(filePath)}")
            Try
                File.Copy(original, temporary)
                Dim duration = DurationOf(temporary)
                write(temporary)
                Using written As New FileStream(temporary, FileMode.Open, FileAccess.ReadWrite)
                    written.Flush(flushToDisk:=True)
                End Using
                If Math.Abs((DurationOf(temporary) - duration).TotalSeconds) > 1 Then
                    Throw New InvalidDataException(LocalizationService.T("Die getaggte Datei ließ sich nicht richtig lesen, das Original blieb unverändert."))
                End If
                PutInPlace(temporary, original)
            Catch ex As IOException When IsDiskFull(ex)
                Throw New DiskFullException(ex)
            Finally
                Try
                    ' Fehlt das Original, ist die Zwischendatei die einzige Fassung, siehe PutInPlace.
                    If File.Exists(original) Then File.Delete(temporary)
                Catch ex As Exception
                    DiagnosticLogService.LogAlways("Tags.Write", $"{temporary}: {ex.Message}")
                End Try
            End Try
        End Sub

        Private Shared Sub PutInPlace(temporary As String, original As String)
            If OperatingSystem.IsWindows() Then
                Try
                    ' Behaelt Zugriffsrechte und Erstellzeit des Originals.
                    File.Replace(temporary, original, Nothing)
                    Return
                Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is PlatformNotSupportedException
                    ' FAT und manche Netzlaufwerke koennen das nicht. Schlaegt es spaet fehl, ist das
                    ' Original schon weg und nur die Zwischendatei da.
                End Try
            End If
            File.Move(temporary, original, overwrite:=True)
        End Sub

        Private Shared Function DurationOf(filePath As String) As TimeSpan
            Using file = TagLib.File.Create(filePath)
                Return If(file.Properties?.Duration, TimeSpan.Zero)
            End Using
        End Function

        ''' <summary>Kein Platz mehr oder Kontingent erschoepft. Jede weitere Datei scheiterte ebenso.</summary>
        Public NotInheritable Class DiskFullException
            Inherits IOException
            Public Sub New(inner As Exception)
                MyBase.New(LocalizationService.T("Der Datenträger ist voll."), inner)
            End Sub
        End Class

        Private Shared Function IsDiskFull(ex As IOException) As Boolean
            Dim code = ex.HResult And &HFFFF
            ' Windows: voll (112, 39) oder Kontingent (1295). Sonst ENOSPC und EDQUOT.
            Return If(OperatingSystem.IsWindows(), code = 112 OrElse code = 39 OrElse code = 1295, code = 28 OrElse code = 122)
        End Function

        Private Shared Sub WriteTags(filePath As String, values As Values)
            Dim genre = SingleGenre(values.Genre)
            Dim isMp3 = String.Equals(Path.GetExtension(filePath), ".mp3", StringComparison.OrdinalIgnoreCase)
            Using file = TagLib.File.Create(filePath)
                ' Die konkrete Instanz des Format-Tags wird vollstaendig geleert, damit keine
                ' Spezialfelder (Kommentar, Bewertung, Lyrics, MusicBrainz usw.) still stehen bleiben.
                Dim tag = PrimaryTag(file)
                ' FLAC fuehrt Bilder in eigenen Bloecken neben den Vorbis Comments; nur die
                ' Sicht der ganzen Datei kommt an sie heran. Ogg und M4A tragen sie im Tag selbst.
                Dim pictureTag = If(TypeOf file Is TagLib.Flac.File, file.Tag, tag)
                ' Ohne neu gezogenes Bild bleibt das vorhandene Frontcover erhalten. Erst ein
                ' neues Bild ersetzt bewusst ALLE bisherigen Bilder durch genau dieses eine.
                Dim retainedCover = pictureTag.Pictures?.FirstOrDefault(Function(picture) picture IsNot Nothing AndAlso picture.Type = TagLib.PictureType.FrontCover)
                If retainedCover Is Nothing Then retainedCover = pictureTag.Pictures?.FirstOrDefault(Function(picture) picture IsNot Nothing)
                If AppSettingsService.Current.TagRemoveOtherFields Then
                    ' ID3 in einer FLAC-Datei ist nicht vorgesehen und wird dort nur von wenigen
                    ' Programmen gelesen - es bleibt nur der eine Tag des Formats stehen.
                    file.RemoveTags(TagLib.TagTypes.Id3v1 Or TagLib.TagTypes.Ape Or If(isMp3, TagLib.TagTypes.None, TagLib.TagTypes.Id3v2))
                    tag.Clear()
                End If
                tag.Title = Clean(values.Title)
                tag.Performers = One(Clean(values.Artist))
                tag.AlbumArtists = One(Clean(values.AlbumArtist))
                tag.Album = Clean(values.Album)
                tag.Year = CUInt(Math.Max(0, values.Year))
                tag.Genres = One(genre)
                tag.Track = CUInt(Math.Max(0, values.TrackNumber))
                ' Die abstrakte Track-Eigenschaft ist eine Zahl und verwirft führende Nullen.
                ' Der ID3v2-Rahmen TRCK und das Vorbis-Feld TRACKNUMBER sind Text; dort bewahren
                ' wir die gewünschte Darstellung. Das M4A-Atom kennt nur die Zahl.
                If AppSettingsService.Current.TagPadTrackNumberToAlbumLength AndAlso values.TrackNumber > 0 Then
                    Dim padded = FormatTrackNumber(values.TrackNumber, values.TotalTracks)
                    Dim id3 = TryCast(tag, TagLib.Id3v2.Tag)
                    If id3 IsNot Nothing Then TagLib.Id3v2.TextInformationFrame.Get(id3, "TRCK", True).Text = {padded}
                    TryCast(tag, TagLib.Ogg.XiphComment)?.SetField("TRACKNUMBER", padded)
                End If
                tag.Disc = CUInt(Math.Max(0, values.DiscNumber))
                tag.AlbumSort = Clean(values.AlbumSortOrder)
                If values.CoverSource IsNot Nothing AndAlso values.CoverSource.Length > 0 Then
                    Dim cover As New TagLib.Picture(New TagLib.ByteVector(ResizeCover(values.CoverSource))) With {
                        .Type = TagLib.PictureType.FrontCover,
                        .MimeType = "image/jpeg"}
                    pictureTag.Pictures = {cover}
                ElseIf retainedCover IsNot Nothing AndAlso AppSettingsService.Current.TagRemoveOtherFields Then
                    pictureTag.Pictures = {retainedCover}
                End If
                file.Save()
            End Using
        End Sub

        ''' <summary>Der eine Tag, den dieses Format traegt - angelegt, falls er noch fehlt.</summary>
        Private Shared Function PrimaryTag(file As TagLib.File) As TagLib.Tag
            Dim type = If(TypeOf file Is TagLib.Mpeg.AudioFile, TagLib.TagTypes.Id3v2,
                       If(TypeOf file Is TagLib.Mpeg4.File, TagLib.TagTypes.Apple, TagLib.TagTypes.Xiph))
            Dim tag = file.GetTag(type, True)
            If tag Is Nothing Then Throw New InvalidDataException(LocalizationService.T("Dieses Dateiformat kann nicht getaggt werden."))
            Return tag
        End Function

        ''' <summary>Bringt ein Coverbild auf die eingestellte Kantenlaenge. Das Seitenverhaeltnis
        ''' bleibt: ein eingescanntes Booklet ist selten quadratisch und stuende sonst gestaucht im
        ''' Tag. Ein bereits kleineres Bild wird NICHT hochgerechnet - das brachte nur Dateigroesse
        ''' und keinen einzigen Bildpunkt mehr.</summary>
        ''' <summary>Fuer den Konverter: dasselbe Verkleinern wie beim Taggen, damit ein
        ''' eingebettetes Titelbild ueberall dieselbe eingestellte Kantenlaenge hat.</summary>
        Friend Shared Function ScaleCoverToSetting(source As Byte()) As Byte()
            Return ResizeCover(source)
        End Function

        Private Shared Function ResizeCover(source As Byte()) As Byte()
            Dim size = AppSettingsService.Current.TagCoverSize
            Using input = SKBitmap.Decode(source)
                If input Is Nothing Then Throw New InvalidDataException(LocalizationService.T("Das Coverbild konnte nicht gelesen werden."))
                Dim scale = Math.Min(1.0, Math.Min(size / CDbl(Math.Max(1, input.Width)), size / CDbl(Math.Max(1, input.Height))))
                Dim width = Math.Max(1, CInt(Math.Round(input.Width * scale)))
                Dim height = Math.Max(1, CInt(Math.Round(input.Height * scale)))
                If width = input.Width AndAlso height = input.Height Then Return Encode(input)
                Using resized = input.Resize(New SKImageInfo(width, height), New SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None))
                    If resized Is Nothing Then Throw New InvalidDataException(LocalizationService.T("Das Coverbild konnte nicht skaliert werden."))
                    Return Encode(resized)
                End Using
            End Using
        End Function

        Private Shared Function Encode(bitmap As SKBitmap) As Byte()
            Using image = SKImage.FromBitmap(bitmap), data = image.Encode(SKEncodedImageFormat.Jpeg, AppSettingsService.Current.TagCoverJpegQuality)
                Return data.ToArray()
            End Using
        End Function

        Private Shared Function RenameForTags(filePath As String, values As Values) As String
            Dim name = BuildFileName(AppSettingsService.Current.TagFileNamePattern, values)
            ' Ein Muster, das nur aus leeren Platzhaltern besteht, darf keine Datei namens ".mp3"
            ' erzeugen. Dann bleibt der bisherige Name stehen.
            If name.Length = 0 Then Return filePath
            Dim target = Path.Combine(Path.GetDirectoryName(filePath), name & Path.GetExtension(filePath))
            If String.Equals(target, filePath, StringComparison.Ordinal) Then Return filePath
            If Not File.Exists(target) Then
                File.Move(filePath, target)
                Return target
            End If
            ' Unterscheidet der Datentraeger Gross und Klein nicht (Windows-Freigabe, NTFS, FAT), ist
            ' das gefundene Ziel die Datei selbst. Das sagt nur der Ordner: dort steht ein Name.
            Dim names = Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target)).Select(Function(entry) Path.GetFileName(entry)).ToList()
            Dim taken = names.Contains(Path.GetFileName(target))
            If Not String.Equals(target, filePath, StringComparison.OrdinalIgnoreCase) OrElse taken AndAlso names.Contains(Path.GetFileName(filePath)) Then
                Throw New IOException(LocalizationService.Format("Zieldatei existiert bereits: {0}", Path.GetFileName(target)))
            End If
            If Not taken Then ChangeCase(filePath, target)
            Return target
        End Function

        ''' <summary>Aendert nur die Schreibweise des Namens. Ueber einen Zwischennamen: manche
        ''' Dateisysteme halten den direkten Weg fuer erledigt und lassen den alten Namen stehen.</summary>
        Private Shared Sub ChangeCase(filePath As String, target As String)
            Dim between = Path.Combine(Path.GetDirectoryName(target), $".ferrumkix-{Guid.NewGuid():N}{Path.GetExtension(target)}")
            File.Move(filePath, between)
            Try
                File.Move(between, target)
            Catch
                File.Move(between, filePath)
                Throw
            End Try
        End Sub

        ''' <summary>Die Platzhalter, die ein Benennungsmuster kennt. Die Schreibweise folgt
        ''' Puddletag, damit ein dort erprobtes Muster hier weiterverwendet werden kann.</summary>
        Public Shared ReadOnly Property PlaceholderNames As String() = {
            "%artist%", "%albumartist%", "%album%", "%title%",
            "%track%", "%totaltracks%", "%disc%", "%year%", "%genre%"}

        ''' <summary>Setzt ein Benennungsmuster in einen Dateinamen ohne Endung um. Wird beim
        ''' Speichern und fuer die Vorschau in den Einstellungen verwendet, damit die Vorschau nie
        ''' etwas anderes zeigt als das spaetere Ergebnis.</summary>
        Public Shared Function BuildFileName(pattern As String, values As Values) As String
            Return BuildFileName(pattern, values, AppSettingsService.Current.TagPadTrackNumberToAlbumLength)
        End Function

        ''' <summary>Dasselbe mit ausdruecklich gewaehltem Auffuellen der Tracknummer. Der
        ''' Konverter hat dafuer eine eigene Einstellung und darf nicht die des Taggens lesen.</summary>
        Public Shared Function BuildFileName(pattern As String, values As Values, padTrackNumber As Boolean) As String
            If values Is Nothing Then Throw New ArgumentNullException(NameOf(values))
            Dim text = AppSettingsService.NormalizeTagFileNamePattern(pattern)
            For Each name In PlaceholderNames
                text = text.Replace(name, TextFor(name, values, padTrackNumber), StringComparison.OrdinalIgnoreCase)
            Next
            Return Sanitize(text)
        End Function

        ''' <summary>Der Wert eines Platzhalters. Die Tracknummer bekommt ihre fuehrenden Nullen
        ''' aus der Einstellung dazu, alles andere steht so da, wie es im Tag steht. Ein
        ''' unbekannter Name bleibt stehen: wer ihn eintippt, meinte vermutlich diesen Text.</summary>
        Private Shared Function TextFor(name As String, values As Values, padTrackNumber As Boolean) As String
            Select Case name.ToLowerInvariant()
                Case "%artist%" : Return Clean(values.Artist)
                Case "%albumartist%" : Return Clean(values.AlbumArtist)
                Case "%album%" : Return Clean(values.Album)
                Case "%title%" : Return Clean(values.Title)
                Case "%genre%" : Return SingleGenre(values.Genre)
                ' Eine fehlende Zahl ist keine Null, sondern nichts: sonst hiesse eine Datei
                ' ohne Nummer "00 - Titel" und eine ohne Disc-Angabe traege eine "0" im Namen.
                ' %year% haelt es seit jeher so; die drei Zahlen tun es jetzt ebenso.
                Case "%track%" : Return If(values.TrackNumber > 0, FormatTrackNumber(values.TrackNumber, values.TotalTracks, padTrackNumber), String.Empty)
                Case "%totaltracks%" : Return If(values.TotalTracks > 0, values.TotalTracks.ToString(CultureInfo.InvariantCulture), String.Empty)
                Case "%disc%" : Return If(values.DiscNumber > 0, values.DiscNumber.ToString(CultureInfo.InvariantCulture), String.Empty)
                Case "%year%" : Return If(values.Year > 0, values.Year.ToString(CultureInfo.InvariantCulture), String.Empty)
                Case Else : Return name
            End Select
        End Function

        ''' <summary>Die Tracknummer als Text, wie sie im Tag, im Dateinamen und in den
        ''' Eingabefeldern erscheint. Ist das Auffuellen eingeschaltet, richtet sich die
        ''' Stellenzahl nach der Titelzahl des Albums, mindestens aber zwei: 01 bei neun oder
        ''' zehn Titeln, 001 bei hundert.
        ''' An einer Stelle entschieden, damit Feld, Tag und Dateiname nie auseinanderlaufen.</summary>
        Public Shared Function FormatTrackNumber(number As Integer, totalTracks As Integer) As String
            Return FormatTrackNumber(number, totalTracks, AppSettingsService.Current.TagPadTrackNumberToAlbumLength)
        End Function

        ''' <summary>Dieselbe Darstellung mit ausdruecklich gewaehltem Auffuellen, fuer den
        ''' Konverter und seine eigene Einstellung.</summary>
        Public Shared Function FormatTrackNumber(number As Integer, totalTracks As Integer, pad As Boolean) As String
            Dim value = Math.Max(0, number)
            If Not pad Then Return value.ToString(CultureInfo.InvariantCulture)
            ' Mindestens zwei Stellen, auch bei einem Album mit weniger als zehn Titeln oder einer
            ' einzeln getaggten Folge: "07" sortiert ueberall gleich, "7" je nach Programm nicht.
            Dim digits = Math.Max(2, Math.Max(totalTracks, value).ToString(CultureInfo.InvariantCulture).Length)
            Return value.ToString(New String("0"c, digits), CultureInfo.InvariantCulture)
        End Function

        ''' <summary>Macht aus dem ausgefuellten Muster einen Namen, den das Dateisystem annimmt.</summary>
        Private Shared Function Sanitize(name As String) As String
            Dim text = If(name, String.Empty)
            For Each bad In Path.GetInvalidFileNameChars() : text = text.Replace(bad, " "c) : Next
            ' Ein leer gebliebener Platzhalter hinterlaesst sonst doppelte Leerzeichen im Namen.
            While text.Contains("  ") : text = text.Replace("  ", " ") : End While
            Return text.Trim().Trim("-"c, "_"c, "."c).Trim()
        End Function

        Private Shared Function One(value As String) As String()
            Return If(String.IsNullOrWhiteSpace(value), Array.Empty(Of String)(), {value})
        End Function
        Private Shared Function Clean(value As String) As String
            Return If(value, String.Empty).Replace(ChrW(0), " "c).Trim()
        End Function
        Private Shared Function SingleGenre(value As String) As String
            Return Clean(value).Replace("//", " ").Replace("/", " ").Trim()
        End Function
    End Class
End Namespace
