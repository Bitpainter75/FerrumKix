Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Reflection
Imports System.Threading
Imports System.Threading.Tasks
Imports Avalonia.Media.Imaging
Imports Avalonia.Threading
Imports FerrumKix.Models
Imports FerrumKix.Services

Namespace ViewModels

    ''' <summary>Was die Anwendung gerade zeigt.</summary>
    Public Enum AppMode
        Player = 0
        Settings = 1
    End Enum

    ''' <summary>Wie es nach dem letzten Titel weitergeht.</summary>
    Public Enum RepeatMode
        [Off] = 0
        All = 1
        [Single] = 2
    End Enum

    ''' <summary>Die Dateiliste und eine eingelegte Audio-CD bleiben getrennte Wiedergabelisten.</summary>
    Public Enum PlaylistKind
        Files = 0
        AudioCd = 1
    End Enum

    Public NotInheritable Class MainWindowViewModel
        Inherits ViewModelBase
        Implements IDisposable

        Private ReadOnly _player As New AudioPlayer()

        ''' <summary>Die vollstaendige Liste in der Reihenfolge, in der sie hinzugefuegt wurde.
        ''' Sie ist die Quelle fuer alles andere: die angezeigten Zeilen, die Abspielreihenfolge
        ''' und die gespeicherte Datei.</summary>
        Private ReadOnly _tracks As New List(Of Track)()
        Private ReadOnly _audioCdTracks As New List(Of Track)()
        ''' <summary>Wird ausgelöst, wenn eine zuvor vorhandene Audio-CD entfernt wurde. Ansichten
        ''' können damit einen laufenden Rip-Vorgang beenden, bevor sie zur lokalen Liste gehen.</summary>
        Public Event AudioCdRemoved As EventHandler
        ''' <summary>Die sichtbare Liste hat den Bereich gewechselt. Die Ansicht besitzt den
        ''' Scrollzustand und setzt ihn deshalb selbst wieder an den Anfang.</summary>
        Public Event PlaylistAreaChanged As EventHandler
        ' Die vom Lyrion-Album gestartete, flüchtige Reihenfolge wird nie gespeichert und tritt
        ' nur an die Stelle der lokalen Liste, solange einer ihrer Titel läuft.
        Private ReadOnly _lyrionTracks As New List(Of Track)()
        Private _lyrionPlayOrder As New List(Of Track)()
        Public Event LyrionPlayOrderChanged(order As IReadOnlyList(Of Track))
        Public Event LyrionCurrentTrackChanged(track As Track)
        Public ReadOnly Property IsPlayingLyrion As Boolean
            Get
                Return _currentTrack IsNot Nothing AndAlso _lyrionTracks.Contains(_currentTrack)
            End Get
        End Property
        Public ReadOnly Property LyrionPlayOrder As IReadOnlyList(Of Track)
            Get
                Return _lyrionPlayOrder.AsReadOnly()
            End Get
        End Property
        ' mpv liefert bei manchen CD-Laufwerken eine absolute Disc-Zeit statt der Zeit des
        ' angewählten Tracks. Der erste gemeldete Wert ist dann unser Bezugspunkt.
        Private _audioCdTimeOffset As Double?
        Private _audioCdPlaybackLoaded As Boolean

        ''' <summary>Die Zeile zu einem Titel. Sie ueberlebt das Neuaufbauen der Anzeige, damit das
        ''' Haekchen vor einem Titel nicht bei jedem Tastendruck im Suchfeld zurueckspringt.</summary>
        Private ReadOnly _rowsByTrack As New Dictionary(Of Track, PlaylistTrackRow)()

        ''' <summary>Welche Gruppen zugeklappt sind. Am Ordnerpfad und nicht an der Zeile: die
        ''' Zeilen entstehen beim Aufbauen neu, der Ordner bleibt.</summary>
        Private ReadOnly _collapsedFolders As New HashSet(Of String)(StringComparer.Ordinal)

        ''' <summary>Die Reihenfolge, in der gespielt wird. Bei Zufall eine gemischte Fassung von
        ''' <c>_tracks</c>, sonst dieselbe Reihenfolge.</summary>
        Private _playOrder As New List(Of Track)()
        ''' <summary>Die Abspielreihenfolge der Audio-CD. Eigene Liste wie bei Lyrion: die CD-Titel
        ''' selbst stehen in der Reihenfolge der Scheibe und sollen dort auch stehen bleiben -
        ''' gemischt wird nur, WORAUS gespielt wird.</summary>
        Private _audioCdPlayOrder As New List(Of Track)()
        ''' <summary>Die Lyrion-Titelliste, die gerade AUF DEM SCHIRM steht - nicht die, aus der
        ''' gespielt wird. Nach einem Halt faengt der Wiedergabeknopf mit ihr an: wer ein anderes
        ''' Album aufgeschlagen hat und auf Wiedergabe drueckt, meint dieses und nicht das vorige.</summary>
        Private _visibleLyrionTracks As New List(Of Track)()

        ''' <summary>Die Lyrion-Titel, deren Haken weg ist - gemerkt an ihrer Stromadresse und
        ''' nicht am Objekt: die Titelliste eines Albums wird bei jedem Sortieren und jedem
        ''' erneuten Oeffnen neu gebaut, und die Haken stuenden danach stillschweigend wieder alle
        ''' da. Die Adresse traegt die Titelkennung des Servers und bleibt dieselbe.
        '''
        ''' <para>Der Satz gilt nur fuer die Wiedergabe in FerrumKix. Laeuft die Wiedergabe auf
        ''' einem Geraet, fuehrt der Server seine eigene Warteschlange; dort spielt das ganze
        ''' Album, und die Haken sind in der Ansicht ausgegraut.</para></summary>
        Private ReadOnly _lyrionDisabledTracks As New HashSet(Of String)(StringComparer.Ordinal)

        Private ReadOnly _shuffleRandom As New Random()

        Private _currentTrack As Track
        Private _currentCover As Bitmap
        Private _mode As AppMode = AppMode.Player
        Private _restartNeeded As Boolean
        Private _searchText As String = String.Empty
        Private _statusText As String = String.Empty
        ' Konvertieren und CD-Rippen beanspruchen dieselben Laufwerke und Dateien wie die
        ' Wiedergabeliste. Dieser Zustand wird von der Fensterdecke verwendet, damit waehrend
        ' des Vorgangs keine weitere Bedienaktion dazwischenfunkt.

        Private _positionSeconds As Double
        Private _durationSeconds As Double
        Private _isPlaying As Boolean
        Private _volume As Double = 80
        Private _isMuted As Boolean
        Private _isShuffle As Boolean
        Private _repeat As RepeatMode = RepeatMode.Off
        Private _sidePanelWidth As Double = 300
        Private _selectedPlaylist As PlaylistKind = PlaylistKind.Files

        ''' <summary>Laeuft gerade ein Ordner-Einlesen. Zwei gleichzeitig waeren erlaubt, aber der
        ''' Balken kann nur eines zeigen, und die Reihenfolge in der Liste wuerde sich mischen.</summary>
        Private _isScanning As Boolean

        ''' <summary>Ein Vergroesserungsfaktor wurde in dieser Sitzung verstellt.</summary>

        ''' <summary>Die veroeffentlichte Fassung, wenn sie von der laufenden abweicht. Sonst leer.</summary>
        Private _availableVersion As String = String.Empty
        Private _updateCheckDone As Boolean
        Private _updateCheckRunning As Boolean

        ''' <summary>Der Abbruch fuer das Einlesen. Beim Beenden wird gezogen, damit ein Lauf ueber
        ''' ein Netzlaufwerk die Anwendung nicht festhaelt.</summary>
        Private ReadOnly _shutdown As New CancellationTokenSource()
        Private _audioCdMonitor As Timer
        Private _audioCdCheckRunning As Integer

        ''' <summary>Nur das JUENGSTE Titelbild darf ankommen. Wer schnell durch die Liste geht,
        ''' startet mehrere Ladevorgaenge; ohne diese Nummer gewinnt der, der zufaellig zuletzt
        ''' fertig wird, und im Fenster steht das Bild eines Titels, der laengst vorbei ist.</summary>
        Private _coverRequest As Integer = 0

        ''' <summary>Nichts geladen: vor dem ersten Abspielen, nach Stop, nach einem Titel, der sich
        ''' nicht oeffnen liess. Unterscheidet fuer MPRIS "angehalten" von "pausiert".</summary>
        Private _isStopped As Boolean = True

        ''' <summary>Wohin es geht, wenn sich der gerade gestartete Titel nicht oeffnen laesst: +1
        ''' weiter, -1 zurueck, 0 gar nicht (der Titel war gezielt gewaehlt).</summary>
        Private _skipDirection As Integer

        ''' <summary>Wie viele Titel hintereinander sich nicht oeffnen liessen. Zurueckgesetzt,
        ''' sobald einer wirklich laeuft.</summary>
        Private _consecutiveFailures As Integer
        Private Const MaxConsecutiveFailures As Integer = 20

        Private _missingCheckRunning As Boolean
        Private _lastMissingCheckUtc As Date = Date.MinValue
        Private Shared ReadOnly MissingCheckInterval As TimeSpan = TimeSpan.FromSeconds(15)

        ''' <summary>Was hinzugefuegt werden soll, waehrend schon eingelesen wird - ein zweiter
        ''' Aufruf aus dem Dateimanager, ein weiteres Ablegen. Es kommt danach dran, statt
        ''' verworfen zu werden.</summary>
        Private ReadOnly _queuedAdds As New Queue(Of (Paths As List(Of String), PlayFirst As Boolean, Replace As Boolean))()

        ''' <param name="startupPaths">Dateien und Ordner aus dem Aufruf. Kommen welche, werden sie
        ''' angehaengt und der erste davon gespielt; das Fortsetzen des zuletzt gespielten Titels
        ''' entfaellt dann - sonst liefe er kurz an, bevor der gewuenschte uebernimmt.</param>
        Public Sub New(Optional startupPaths As IEnumerable(Of String) = Nothing)
            Rows = New ObservableCollection(Of PlaylistRow)()

            HookLyrionRemote()
            PlayPauseCommand = New DelegateCommand(AddressOf TogglePlayPause)
            StopCommand = New DelegateCommand(AddressOf StopPlayback)
            NextCommand = New DelegateCommand(Sub() PlayNext(userRequested:=True))
            PreviousCommand = New DelegateCommand(AddressOf PlayPrevious)
            ToggleShuffleCommand = New DelegateCommand(Sub() IsShuffle = Not IsShuffle)
            CycleRepeatCommand = New DelegateCommand(AddressOf CycleRepeat)
            ToggleMuteCommand = New DelegateCommand(Sub() IsMuted = Not IsMuted)
            ClearPlaylistCommand = New DelegateCommand(AddressOf ClearPlaylist)
            ShowFilesPlaylistCommand = New DelegateCommand(Sub() SelectedPlaylist = PlaylistKind.Files)
            ShowAudioCdPlaylistCommand = New DelegateCommand(Sub() SelectedPlaylist = PlaylistKind.AudioCd)
            ClearSearchCommand = New DelegateCommand(Sub() SearchText = String.Empty)
            RemoveMissingTracksCommand = New DelegateCommand(AddressOf RemoveMissingTracks)
            IdentifyAudioCdCommand = New DelegateCommand(AddressOf IdentifyAudioCdAgain)
            OpenSettingsCommand = New DelegateCommand(Sub() Mode = AppMode.Settings)
            ClosePanelCommand = New DelegateCommand(AddressOf CloseSettings)
            ' Der Parameter kommt aus dem AXAML und ist dort eine Zeichenkette, auch wenn eine Zahl
            ' darin steht. Ausdruecklich gewandelt statt CInt auf ein Object: das waere eine spaete
            ' Wandlung, die erst zur Laufzeit auffaellt, wenn jemand etwas anderes hineinschreibt.
            SetFontSizeCommand = New DelegateCommand(
                Sub(parameter)
                    Dim offset As Integer
                    If Integer.TryParse(Convert.ToString(parameter, Globalization.CultureInfo.InvariantCulture),
                                        offset) Then SetFontSizeOffset(offset)
                End Sub)
            SetAccentColorCommand = New DelegateCommand(Sub(parameter) SetAccentColor(TryCast(parameter, String)))
            SetAccentStrengthCommand = New DelegateCommand(
                Sub(parameter)
                    Dim strength As Integer
                    If Integer.TryParse(Convert.ToString(parameter, Globalization.CultureInfo.InvariantCulture),
                                        strength) Then SetAccentStrength(strength)
                End Sub)
            SetThemeModeCommand = New DelegateCommand(Sub(parameter) SetThemeMode(TryCast(parameter, String)))
            SetWindowButtonsSideCommand = New DelegateCommand(Sub(parameter) SetWindowButtonsSide(TryCast(parameter, String)))

            For Each language In LocalizationService.Languages
                LanguageChoices.Add(New LanguageChoice(language.Key, language.Name))
            Next
            BuildAppearanceChoices()
            BuildReplayGainChoices()
            LoadSettings()
            WirePlayer()
            _player.Start()
            _audioCdMonitor = New Timer(Sub() CheckAudioCd(), Nothing, TimeSpan.Zero, TimeSpan.FromSeconds(5))
            ' VOR dem Wiederherstellen: dann bekommt schon der zuletzt gespielte Titel sein Bild
            ' fuer MPRIS.
            ConnectToSession()

            Dim openAtStart = If(startupPaths?.ToList(), New List(Of String)())
            RestorePlaylist(allowResume:=openAtStart.Count = 0)

            ' Welche Dateien fehlen, klaert sich im Hintergrund. Die Liste steht bis dahin schon da.
            Dispatcher.UIThread.Post(Sub() CheckMissingFiles(reportCount:=True))

            ' Ueber den Dispatcher und nicht direkt: das Einlesen wartet auf Hintergrundarbeit und
            ' soll danach auf dem Oberflaechenfaden weitermachen, und der laeuft erst, wenn das
            ' Fenster steht.
            If openAtStart.Count > 0 Then
                Dispatcher.UIThread.Post(Async Sub() Await AddPathsAsync(openAtStart, playFirst:=True))
            End If
        End Sub

        ' Die Wiedergabeliste

        Public ReadOnly Property Rows As ObservableCollection(Of PlaylistRow)

        Public ReadOnly Property PlayPauseCommand As DelegateCommand
        Public ReadOnly Property StopCommand As DelegateCommand
        Public ReadOnly Property NextCommand As DelegateCommand
        Public ReadOnly Property PreviousCommand As DelegateCommand
        Public ReadOnly Property ToggleShuffleCommand As DelegateCommand
        Public ReadOnly Property CycleRepeatCommand As DelegateCommand
        Public ReadOnly Property ToggleMuteCommand As DelegateCommand
        Public ReadOnly Property ClearPlaylistCommand As DelegateCommand
        Public ReadOnly Property ShowFilesPlaylistCommand As DelegateCommand
        Public ReadOnly Property ShowAudioCdPlaylistCommand As DelegateCommand
        Public ReadOnly Property ClearSearchCommand As DelegateCommand
        Public ReadOnly Property OpenSettingsCommand As DelegateCommand
        Public ReadOnly Property ClosePanelCommand As DelegateCommand
        Public ReadOnly Property IdentifyAudioCdCommand As DelegateCommand
        Public ReadOnly Property RemoveMissingTracksCommand As DelegateCommand

        Public Property Mode As AppMode
            Get
                Return _mode
            End Get
            Set(value As AppMode)
                If SetField(_mode, value) Then
                    RaisePropertyChanged(NameOf(IsPlayerVisible))
                    RaisePropertyChanged(NameOf(IsSettingsVisible))
                    ClearStatus()
                    ' Die Frage nach einer neueren Fassung stellt sich nur hier - der Hinweis steht
                    ' neben der Versionsangabe, und woanders wird nichts abgefragt.
                    If value = AppMode.Settings Then BeginUpdateCheck()
                End If
            End Set
        End Property

        Public ReadOnly Property IsPlayerVisible As Boolean
            Get
                Return _mode = AppMode.Player
            End Get
        End Property

        Public ReadOnly Property IsSettingsVisible As Boolean
            Get
                Return _mode = AppMode.Settings
            End Get
        End Property

        ''' <summary>Der Filter ueber der Liste. Jeder Tastendruck baut die Zeilen neu auf; bei
        ''' einigen tausend Titeln ist das eine Sache von Millisekunden, weil nur Zeichenketten
        ''' verglichen werden.</summary>
        Public Property SearchText As String
            Get
                Return _searchText
            End Get
            Set(value As String)
                If SetField(_searchText, If(value, String.Empty)) Then
                    RaisePropertyChanged(NameOf(HasSearchText))
                    RebuildRows()
                End If
            End Set
        End Property

        Public ReadOnly Property HasSearchText As Boolean
            Get
                Return Not String.IsNullOrEmpty(_searchText)
            End Get
        End Property

        ''' <summary>Die Zeile unter der Liste: "8 / 00:32:21 / 74,51 MB".</summary>
        Public ReadOnly Property PlaylistSummary As String
            Get
                Dim tracks = ActiveTracks()
                If tracks.Count = 0 Then Return String.Empty
                Dim totalSeconds = tracks.Sum(Function(t) t.DurationSeconds)
                Dim totalBytes = tracks.Sum(Function(t) t.FileSize)
                Dim sizeText = Track.FormatFileSize(totalBytes)
                Return If(String.IsNullOrEmpty(sizeText), $"{tracks.Count} / {FormatLongDuration(totalSeconds)}",
                          $"{tracks.Count} / {FormatLongDuration(totalSeconds)} / {sizeText}")
            End Get
        End Property

        Public ReadOnly Property IsPlaylistEmpty As Boolean
            Get
                Return ActiveTracks().Count = 0
            End Get
        End Property

        Public Property SelectedPlaylist As PlaylistKind
            Get
                Return _selectedPlaylist
            End Get
            Set(value As PlaylistKind)
                If Not SetField(_selectedPlaylist, value) Then Return
                RaisePropertyChanged(NameOf(IsFilesPlaylistSelected))
                RaisePropertyChanged(NameOf(IsAudioCdPlaylistSelected))
                RebuildRows()
                If value = PlaylistKind.AudioCd Then ShowAudioCdContext()
                ClearStatus()
                RaiseEvent PlaylistAreaChanged(Me, EventArgs.Empty)
            End Set
        End Property

        Public ReadOnly Property IsFilesPlaylistSelected As Boolean
            Get
                Return _selectedPlaylist = PlaylistKind.Files
            End Get
        End Property

        Public ReadOnly Property IsAudioCdPlaylistSelected As Boolean
            Get
                Return _selectedPlaylist = PlaylistKind.AudioCd
            End Get
        End Property

        Public ReadOnly Property HasAudioCd As Boolean
            Get
                Return _audioCdTracks.Count > 0
            End Get
        End Property

        Private Function ActiveTracks() As List(Of Track)
            Return If(_selectedPlaylist = PlaylistKind.AudioCd, _audioCdTracks, _tracks)
        End Function

        ''' <summary>Das Öffnen des CD-Tabs ist ein Bereichswechsel, keine Wiedergabeaktion.
        ''' Trotzdem darf keine Datei und kein Lyrion-Player im Hintergrund weiterlaufen. Der
        ''' erste CD-Titel liefert zugleich die erkannte Albumansicht links; erst ein Doppelklick
        ''' startet die CD wirklich.</summary>
        Private Sub ShowAudioCdContext()
            Dim context = _audioCdTracks.FirstOrDefault()
            If context Is Nothing Then Return
            If _currentTrack Is Nothing OrElse Not _currentTrack.IsAudioCdTrack Then StopPlayback()
            _currentTrack = context
            _isStopped = True
            IsPlaying = False
            PositionSeconds = 0
            DurationSeconds = context.DurationSeconds
            RaisePropertyChanged(NameOf(IsPlayingLyrion))
            RaiseCurrentTrackChanged()
            UpdatePlayingRow()
            LoadCoverAsync(context)
            PublishMpris()
        End Sub

        ' Einstellungen. Sie stehen hier und nicht in einem eigenen Bauplan, weil es (noch) wenige
        ' sind und jede von ihnen unmittelbar auf den Spieler oder die Ansicht wirkt. Kommen mehr
        ' dazu, gehoeren sie in einen SettingsViewModel neben diesen hier.

        Public Property IsGaplessEnabled As Boolean
            Get
                Return AppSettingsService.Current.GaplessPlayback
            End Get
            Set(value As Boolean)
                If AppSettingsService.Current.GaplessPlayback = value Then Return
                AppSettingsService.Current.GaplessPlayback = value
                _player.SetGapless(value)
                RaisePropertyChanged()
            End Set
        End Property

        Public Property TagAlbumArtistFollowsArtist As Boolean
            Get
                Return AppSettingsService.Current.TagAlbumArtistFollowsArtist
            End Get
            Set(value As Boolean)
                AppSettingsService.Current.TagAlbumArtistFollowsArtist = value
                AppSettingsService.Save()
            End Set
        End Property
        Public Property TagAlbumSortFollowsYear As Boolean
            Get
                Return AppSettingsService.Current.TagAlbumSortFollowsYear
            End Get
            Set(value As Boolean)
                AppSettingsService.Current.TagAlbumSortFollowsYear = value
                AppSettingsService.Save()
            End Set
        End Property

        Public Property TagRemoveOtherFields As Boolean
            Get
                Return AppSettingsService.Current.TagRemoveOtherFields
            End Get
            Set(value As Boolean)
                AppSettingsService.Current.TagRemoveOtherFields = value
                AppSettingsService.Save()
            End Set
        End Property

        Public Property TagPadTrackNumberToAlbumLength As Boolean
            Get
                Return AppSettingsService.Current.TagPadTrackNumberToAlbumLength
            End Get
            Set(value As Boolean)
                AppSettingsService.Current.TagPadTrackNumberToAlbumLength = value
                AppSettingsService.Save()
                RaisePropertyChanged(NameOf(TagFileNamePatternPreview))
            End Set
        End Property

        ''' <summary>Das ausfuehrliche Diagnoseprotokoll. Ab Werk aus - es soll im Normalbetrieb
        ''' keine Datei anwachsen -, und ueber diesen Schalter einzuschalten, wenn etwas
        ''' nachzuvollziehen ist. Ausnahmen haengen NICHT daran: die gehen immer nach errors.log,
        ''' denn was schiefgeht, will man nachtraeglich sehen koennen, und dafuer laesst es sich
        ''' nicht vorher einschalten.</summary>
        Public Property EnableDiagnosticLogging As Boolean
            Get
                Return AppSettingsService.Current.EnableDiagnosticLogging
            End Get
            Set(value As Boolean)
                AppSettingsService.Current.EnableDiagnosticLogging = value
                AppSettingsService.Save()
                ' Der Dienst merkt sich den Schalter, statt ihn bei jeder Zeile aus der Datei zu
                ' lesen - also muss ihm das Umlegen gesagt werden.
                DiagnosticLogService.RefreshEnabled(value)
            End Set
        End Property

        ''' <summary>Der Ordner, in dem Protokolle und Einstellungen liegen. Steht als reiner Pfad
        ''' in der Einstellungsseite und wird deshalb nicht uebersetzt.</summary>
        Public ReadOnly Property DiagnosticLogFolder As String
            Get
                Return DiagnosticLogService.AppDataDirectory
            End Get
        End Property

        ''' <summary>Das Benennungsmuster fuer getaggte Dateien, in der Schreibweise von
        ''' Puddletag. Siehe <see cref="TagWriteService.BuildFileName"/>.</summary>
        Public Property TagFileNamePattern As String
            Get
                Return AppSettingsService.Current.TagFileNamePattern
            End Get
            Set(value As String)
                AppSettingsService.Current.TagFileNamePattern = AppSettingsService.NormalizeTagFileNamePattern(value)
                AppSettingsService.Save()
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(TagFileNamePatternPreview))
            End Set
        End Property

        ''' <summary>Ein erfundener Titel, am eingestellten Muster vorgefuehrt. Ein Muster
        ''' liest sich schlecht; ein Dateiname liest sich sofort.</summary>
        Public ReadOnly Property TagFileNamePatternPreview As String
            Get
                Try
                    Return TagWriteService.BuildFileName(TagFileNamePattern, SampleTagValues) & ".mp3"
                Catch ex As Exception
                    Return String.Empty
                End Try
            End Get
        End Property

        Private Shared ReadOnly Property SampleTagValues As TagWriteService.Values
            Get
                Return New TagWriteService.Values With {
                    .Artist = "Pink Floyd", .AlbumArtist = "Pink Floyd", .Album = "The Dark Side of the Moon",
                    .Title = "Money", .Genre = "Rock", .Year = 1973,
                    .TrackNumber = 6, .TotalTracks = 10, .DiscNumber = 1}
            End Get
        End Property
        Public Property ConverterDefaultFormat As Integer
            Get
                Return AppSettingsService.Current.ConverterDefaultFormat
            End Get
            Set(value As Integer)
                AppSettingsService.Current.ConverterDefaultFormat = Math.Clamp(value, 0, 2)
                AppSettingsService.Save()
                ' Die Vorschau des Dateinamens traegt die Endung des Standardformats.
                RaisePropertyChanged(NameOf(ConverterFileNamePatternPreview))
            End Set
        End Property
        Public Property ConverterDefaultBitrateIndex As Integer
            Get
                ' Ueber die gepruefte Bitrate, damit ein fremder Wert in der Einstellungsdatei die
                ' Auswahlliste nicht leer laesst (Array.IndexOf gaebe -1).
                Return Array.IndexOf(AppSettingsService.ConverterBitrates, AppSettingsService.NormalizeConverterBitrate(AppSettingsService.Current.ConverterDefaultBitrate))
            End Get
            Set(value As Integer)
                Dim rates = AppSettingsService.ConverterBitrates
                AppSettingsService.Current.ConverterDefaultBitrate = rates(Math.Clamp(value, 0, rates.Length - 1))
                AppSettingsService.Save()
            End Set
        End Property
        Public Property ConverterDefaultVbr As Boolean
            Get
                Return AppSettingsService.Current.ConverterDefaultVbr
            End Get
            Set(value As Boolean)
                AppSettingsService.Current.ConverterDefaultVbr = value
                AppSettingsService.Save()
            End Set
        End Property

        ''' <summary>Das Benennungsmuster fuer die erzeugten Dateien des Konverters, in
        ''' derselben Schreibweise wie beim Taggen. Es gilt auch fuer den Rip einer Audio-CD.</summary>
        Public Property ConverterFileNamePattern As String
            Get
                Return AppSettingsService.Current.ConverterFileNamePattern
            End Get
            Set(value As String)
                AppSettingsService.Current.ConverterFileNamePattern = AppSettingsService.NormalizeConverterFileNamePattern(value)
                AppSettingsService.Save()
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(ConverterFileNamePatternPreview))
            End Set
        End Property

        ''' <summary>Derselbe erfundene Titel wie beim Taggen, am Muster des Konverters
        ''' vorgefuehrt - mit der Endung des eingestellten Standardformats.</summary>
        Public ReadOnly Property ConverterFileNamePatternPreview As String
            Get
                Try
                    Return TagWriteService.BuildFileName(ConverterFileNamePattern, SampleTagValues,
                                                            AppSettingsService.Current.ConverterPadTrackNumberToAlbumLength) & ConverterPreviewExtension
                Catch ex As Exception
                    Return String.Empty
                End Try
            End Get
        End Property

        Private Shared ReadOnly Property ConverterPreviewExtension As String
            Get
                Select Case AppSettingsService.Current.ConverterDefaultFormat
                    Case 1 : Return ".flac"
                    Case 2 : Return ".ogg"
                    Case Else : Return ".mp3"
                End Select
            End Get
        End Property

        ''' <summary>Die Tracknummer im Dateinamen einer Umwandlung auffuellen. Getrennt von der
        ''' gleichlautenden Einstellung des Taggens.</summary>
        Public Property ConverterPadTrackNumberToAlbumLength As Boolean
            Get
                Return AppSettingsService.Current.ConverterPadTrackNumberToAlbumLength
            End Get
            Set(value As Boolean)
                AppSettingsService.Current.ConverterPadTrackNumberToAlbumLength = value
                AppSettingsService.Save()
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(ConverterFileNamePatternPreview))
            End Set
        End Property
        Public Property TagGenresText As String
            Get
                Return String.Join(Environment.NewLine, AppSettingsService.Current.TagGenres)
            End Get
            Set(value As String)
                AppSettingsService.Current.TagGenres = If(value, String.Empty).Split({Environment.NewLine}, StringSplitOptions.RemoveEmptyEntries).
                    Select(Function(entry) entry.Trim()).Where(Function(entry) entry.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList()
                AppSettingsService.Save()
            End Set
        End Property
        Public Property LyrionServerUrl As String
            Get
                Return AppSettingsService.ActiveLyrionServer.Url
            End Get
            Set(value As String)
                AppSettingsService.ActiveLyrionServer.Url = If(value, String.Empty).Trim()
                AppSettingsService.Save()
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(HasLyrionServer))
            End Set
        End Property
        ''' <summary>Die Lyrion-Bibliothek wird erst angeboten, wenn eine Serveradresse
        ''' hinterlegt ist. So bleibt die Wiedergabeliste ohne unkonfigurierten Leereintrag.</summary>
        Public ReadOnly Property HasLyrionServer As Boolean
            Get
                Return AppSettingsService.Current.LyrionServers.Any(Function(server) Not String.IsNullOrWhiteSpace(server.Url))
            End Get
        End Property
        Public Property LyrionClientName As String
            Get
                Return AppSettingsService.Current.LyrionClientName
            End Get
            Set(value As String)
                AppSettingsService.Current.LyrionClientName = If(value, String.Empty).Trim()
                AppSettingsService.Save()
            End Set
        End Property

        ''' <summary>Die Kantenlaenge, auf die ein Titelbild beim Speichern gebracht wird - und mit
        ''' der die Audio-CD-Erkennung ihr Bild holt.</summary>
        Public Property TagCoverSize As Integer
            Get
                Return AppSettingsService.Current.TagCoverSize
            End Get
            Set(value As Integer)
                AppSettingsService.Current.TagCoverSize = Math.Clamp(value, 64, 3000)
                AppSettingsService.Save()
                RaisePropertyChanged()
            End Set
        End Property

        ''' <summary>Wohin eine Audio-CD gerippt wird. Leer heisst: der Musikordner des Nutzers.
        ''' Der Konverter schlaegt diesen Ordner vor, wenn nur CD-Titel in der Liste stehen - bei
        ''' Dateien bleibt es sinnvoller beim Ordner der Dateien selbst.</summary>
        Public Property CdRipTargetPath As String
            Get
                Return AppSettingsService.Current.CdRipTargetPath
            End Get
            Set(value As String)
                AppSettingsService.Current.CdRipTargetPath = If(value, String.Empty).Trim()
                AppSettingsService.Save()
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(CdRipTargetHint))
            End Set
        End Property

        Public Property CdRipSubfolderPattern As String
            Get
                Return AppSettingsService.Current.CdRipSubfolderPattern
            End Get
            Set(value As String)
                AppSettingsService.Current.CdRipSubfolderPattern = If(value, String.Empty).Trim()
                AppSettingsService.Save()
                RaisePropertyChanged()
            End Set
        End Property

        ''' <summary>Ersetzt die lokale Liste durch die gelesene M3U. Das Einlesen der Tags bleibt
        ''' derselbe Weg wie beim Hinzufuegen von Dateien.
        '''
        ''' <para>Hier kommt jede M3U an, gleich ob aus dem Dialog, per Ablegen, aus dem Aufruf, von
        ''' einem zweiten Aufruf oder ueber MPRIS. Mehrere Aufrufer koennen eine Ausnahme nicht
        ''' behandeln, eine unlesbare Datei endet deshalb in der Statuszeile.</para>
        '''
        ''' <para>Die alte Liste weicht erst, wenn die neue etwas Abspielbares enthaelt.</para></summary>
        Public Async Function LoadM3uAsync(path As String) As Task
            Dim syncTarget As String = String.Empty
            Dim paths As List(Of String)
            Try
                paths = M3uPlaylistService.Load(path, syncTarget)
            Catch ex As Exception
                DiagnosticLogService.LogException("Playlist.M3uLoad", ex)
                StatusText = LocalizationService.T("Wiedergabeliste konnte nicht geladen werden.")
                Return
            End Try
            ' Nicht abgewartet: die Titel sollen da sein, auch solange niemand geantwortet hat.
            OfferSyncTarget(path, syncTarget)
            Await ReadPathsAsync(paths, playFirst:=False, replace:=True)
        End Function

        ''' <summary>Fragt, ob der Zielordner aus einer Wiedergabeliste gelten soll. Eine solche Datei
        ''' kann von irgendwem stammen, und in diesem Ordner schreibt und loescht der Abgleich. Ohne
        ''' Zustimmung bleibt der eingestellte Ordner, wie er ist.</summary>
        Private Async Sub OfferSyncTarget(playlistPath As String, syncTarget As String)
            Try
                Dim offered = If(syncTarget, String.Empty).Trim()
                ' Der Server von jetzt, nicht der beim Beantworten der Frage gewaehlte.
                Dim index = AppSettingsService.Current.ActiveLyrionServerIndex
                Dim server = AppSettingsService.ActiveLyrionServer
                Dim current = If(server.SyncTargetPath, String.Empty).Trim()
                If offered.Length = 0 OrElse String.Equals(IO.Path.TrimEndingDirectorySeparator(offered),
                                                           IO.Path.TrimEndingDirectorySeparator(current), StringComparison.Ordinal) Then Return

                Dim details = LocalizationService.Format("Neu: {0}", offered)
                If current.Length > 0 Then details &= Environment.NewLine & LocalizationService.Format("Bisher: {0}", current)
                Dim confirmed = Await ShowConfirmWhenFreeAsync(
                    LocalizationService.T("Zielordner für den Favoritenabgleich übernehmen?"),
                    LocalizationService.Format("Die Wiedergabeliste {0} nennt einen Zielordner für den Favoritenabgleich. Soll er für {1} gelten?",
                                               IO.Path.GetFileName(playlistPath), LyrionServerName(index)),
                    details, LocalizationService.T("Zielordner übernehmen"), LocalizationService.T("Nicht übernehmen"))
                If Not confirmed Then Return
                server.SyncTargetPath = offered
                AppSettingsService.Save()
                RaisePropertyChanged(NameOf(LyrionSyncTargetPath))
            Catch ex As Exception
                DiagnosticLogService.LogException("Playlist.SyncTarget", ex)
            End Try
        End Sub

        Public Sub SaveM3u(path As String)
            M3uPlaylistService.Save(path, _tracks, AppSettingsService.ActiveLyrionServer.SyncTargetPath)
        End Sub

        ''' <summary>Was tatsaechlich genommen wird - damit im Dialog steht, wohin es geht, auch
        ''' wenn das Feld leer ist.</summary>
        Public ReadOnly Property CdRipTargetHint As String
            Get
                Return LocalizationService.Format("Ohne eigene Angabe: {0}", AppSettingsService.ResolvedCdRipTarget)
            End Get
        End Property

        ''' <summary>Der Zielordner des Favoritenabgleichs. Siehe
        ''' <see cref="LyrionFavoriteSyncService"/>.</summary>
        Public Property LyrionSyncTargetPath As String
            Get
                Return AppSettingsService.ActiveLyrionServer.SyncTargetPath
            End Get
            Set(value As String)
                AppSettingsService.ActiveLyrionServer.SyncTargetPath = If(value, String.Empty).Trim()
                AppSettingsService.Save()
                RaisePropertyChanged()
            End Set
        End Property

        Public Function LyrionServerName(index As Integer) As String
            AppSettingsService.NormalizeLyrionServers(AppSettingsService.Current)
            Dim server = AppSettingsService.Current.LyrionServers(Math.Clamp(index, 0, 2))
            If Not String.IsNullOrWhiteSpace(server.Name) Then Return server.Name
            If String.IsNullOrWhiteSpace(server.Url) Then Return "Lyrion Server " & (index + 1).ToString(CultureInfo.InvariantCulture)
            Try : Return New Uri(server.Url).Host : Catch : Return server.Url : End Try
        End Function

        Public ReadOnly Property LyrionServers As List(Of LyrionServerProfile)
            Get
                AppSettingsService.NormalizeLyrionServers(AppSettingsService.Current)
                Return AppSettingsService.Current.LyrionServers
            End Get
        End Property

        Public Function HasLyrionServerAt(index As Integer) As Boolean
            AppSettingsService.NormalizeLyrionServers(AppSettingsService.Current)
            Return Not String.IsNullOrWhiteSpace(AppSettingsService.Current.LyrionServers(Math.Clamp(index, 0, 2)).Url)
        End Function

        Public ReadOnly Property LyrionServerOneName As String
            Get
                Return LyrionServerName(0)
            End Get
        End Property
        Public ReadOnly Property LyrionServerTwoName As String
            Get
                Return LyrionServerName(1)
            End Get
        End Property
        Public ReadOnly Property LyrionServerThreeName As String
            Get
                Return LyrionServerName(2)
            End Get
        End Property
        Public ReadOnly Property HasLyrionServerOne As Boolean
            Get
                Return HasLyrionServerAt(0)
            End Get
        End Property
        Public ReadOnly Property HasLyrionServerTwo As Boolean
            Get
                Return HasLyrionServerAt(1)
            End Get
        End Property
        Public ReadOnly Property HasLyrionServerThree As Boolean
            Get
                Return HasLyrionServerAt(2)
            End Get
        End Property

        Public Sub SelectLyrionServer(index As Integer)
            AppSettingsService.Current.ActiveLyrionServerIndex = Math.Clamp(index, 0, 2)
            AppSettingsService.Save()
            RaisePropertyChanged(NameOf(LyrionServerUrl))
            RaisePropertyChanged(NameOf(LyrionSyncTargetPath))
            RaisePropertyChanged(NameOf(LyrionServerOneName))
            RaisePropertyChanged(NameOf(LyrionServerTwoName))
            RaisePropertyChanged(NameOf(LyrionServerThreeName))
        End Sub

        Private Sub CloseSettings()
            AppSettingsService.Save()
            RaisePropertyChanged(NameOf(HasLyrionServer))
            RaisePropertyChanged(NameOf(HasLyrionServerOne))
            RaisePropertyChanged(NameOf(HasLyrionServerTwo))
            RaisePropertyChanged(NameOf(HasLyrionServerThree))
            RaisePropertyChanged(NameOf(LyrionServerOneName))
            RaisePropertyChanged(NameOf(LyrionServerTwoName))
            RaisePropertyChanged(NameOf(LyrionServerThreeName))
            Mode = AppMode.Player
        End Sub

        Public Property IsResumeOnStart As Boolean
            Get
                Return AppSettingsService.Current.ResumeOnStart
            End Get
            Set(value As Boolean)
                If AppSettingsService.Current.ResumeOnStart = value Then Return
                AppSettingsService.Current.ResumeOnStart = value
                RaisePropertyChanged()
            End Set
        End Property

        ' Das Symbol im Infobereich. Das Symbol selbst haengt an der Anwendung (siehe
        ' TrayIconService) und hoert auf die Meldung von ShowTrayIcon; Minimieren und Schliessen
        ' liest das Fenster jedes Mal frisch aus den Einstellungen.

        Public Property ShowTrayIcon As Boolean
            Get
                Return AppSettingsService.Current.ShowTrayIcon
            End Get
            Set(value As Boolean)
                If AppSettingsService.Current.ShowTrayIcon = value Then Return
                AppSettingsService.Current.ShowTrayIcon = value
                RaisePropertyChanged()
            End Set
        End Property

        Public Property MinimizeToTray As Boolean
            Get
                Return AppSettingsService.Current.MinimizeToTray
            End Get
            Set(value As Boolean)
                If AppSettingsService.Current.MinimizeToTray = value Then Return
                AppSettingsService.Current.MinimizeToTray = value
                RaisePropertyChanged()
            End Set
        End Property

        Public Property CloseToTray As Boolean
            Get
                Return AppSettingsService.Current.CloseToTray
            End Get
            Set(value As Boolean)
                If AppSettingsService.Current.CloseToTray = value Then Return
                AppSettingsService.Current.CloseToTray = value
                RaisePropertyChanged()
            End Set
        End Property

        ' Lautstaerkeangleichung (ReplayGain). In den Einstellungen steht die Stufe als Zahl:
        ' 0 = aus, 1 = nach Titel, 2 = nach Album, 3 = automatisch.

        Public ReadOnly Property ReplayGainChoices As New ObservableCollection(Of ReplayGainChoice)()

        Public Property SelectedReplayGain As ReplayGainChoice
            Get
                Return ReplayGainChoices.FirstOrDefault(Function(c) c.Mode = AppSettingsService.Current.ReplayGainMode)
            End Get
            Set(value As ReplayGainChoice)
                If value Is Nothing OrElse value.Mode = AppSettingsService.Current.ReplayGainMode Then Return
                AppSettingsService.Current.ReplayGainMode = value.Mode
                ApplyReplayGain()
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(IsReplayGainEnabled))
            End Set
        End Property

        Public ReadOnly Property IsReplayGainEnabled As Boolean
            Get
                Return AppSettingsService.Current.ReplayGainMode <> 0
            End Get
        End Property

        Public Property ReplayGainPreamp As Double
            Get
                Return AppSettingsService.Current.ReplayGainPreamp
            End Get
            Set(value As Double)
                Dim normalized = AppSettingsService.NormalizeReplayGainPreamp(value)
                If AppSettingsService.Current.ReplayGainPreamp = normalized Then Return
                AppSettingsService.Current.ReplayGainPreamp = normalized
                ApplyReplayGain()
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(ReplayGainPreampText))
            End Set
        End Property

        ''' <summary>"+2,5 dB" - mit Vorzeichen, weil der Regler um die Null herum steht.</summary>
        Public ReadOnly Property ReplayGainPreampText As String
            Get
                Return AppSettingsService.Current.ReplayGainPreamp.ToString("+0.0;-0.0;0", Globalization.CultureInfo.CurrentCulture) & " dB"
            End Get
        End Property

        Private Sub BuildReplayGainChoices()
            ReplayGainChoices.Add(New ReplayGainChoice(0, "Aus"))
            ReplayGainChoices.Add(New ReplayGainChoice(1, "Nach Titel"))
            ReplayGainChoices.Add(New ReplayGainChoice(2, "Nach Album"))
            ReplayGainChoices.Add(New ReplayGainChoice(3, "Automatisch"))
        End Sub

        Private Sub ApplyReplayGain()
            _player.SetReplayGain(ResolveReplayGainMode(), AppSettingsService.Current.ReplayGainPreamp)
        End Sub

        ''' <summary>"Automatisch" gleicht nach Album an, bei zufaelliger Reihenfolge nach Titel: dort
        ''' folgen Titel verschiedener Alben aufeinander, und nur die Titelangabe bringt sie auf
        ''' eine Hoehe. Ein Album am Stueck behaelt mit der Albumangabe seine leisen und lauten
        ''' Stellen.</summary>
        Private Function ResolveReplayGainMode() As String
            Select Case AppSettingsService.Current.ReplayGainMode
                Case 1 : Return "track"
                Case 2 : Return "album"
                Case 3 : Return If(_isShuffle, "track", "album")
                Case Else : Return "no"
            End Select
        End Function

        Public Property IsBlurredBackgroundVisible As Boolean
            Get
                Return AppSettingsService.Current.ShowBlurredBackground
            End Get
            Set(value As Boolean)
                If AppSettingsService.Current.ShowBlurredBackground = value Then Return
                AppSettingsService.Current.ShowBlurredBackground = value
                RaisePropertyChanged()
                RaisePropertyChanged(NameOf(IsCoverBackdropVisible))
            End Set
        End Property

        ''' <summary>Der unscharfe Hintergrund wird nur gezeichnet, wenn er eingeschaltet ist UND
        ''' es ein Bild dazu gibt. Zwei Bedingungen an einer Stelle, damit die Ansicht sie nicht
        ''' verknuepfen muss.</summary>
        Public ReadOnly Property IsCoverBackdropVisible As Boolean
            Get
                Return AppSettingsService.Current.ShowBlurredBackground AndAlso _currentCover IsNot Nothing
            End Get
        End Property

        ' Schriftgroesse, Akzentfarbe, Vergroesserung

        Public ReadOnly Property FontSizeChoices As New ObservableCollection(Of FontSizeChoice)()
        Public ReadOnly Property AccentChoices As New ObservableCollection(Of AccentChoice)()

        ''' <summary>Die angeschlossenen Bildschirme. Bleibt leer, bis das Fenster sie meldet -
        ''' vorher weiss die Anwendung nichts von ihnen.</summary>
        Public ReadOnly Property ScreenScales As New ObservableCollection(Of ScreenScaleRow)()

        Public ReadOnly Property LanguageChoices As New ObservableCollection(Of LanguageChoice)()

        ''' <summary>Die gewaehlte Sprache. Wirkt sofort: das AXAML zieht die Anwendung ueber
        ''' LocalizationService.LanguageChanged nach, die Texte aus dem Code hier.</summary>
        Public Property SelectedLanguage As LanguageChoice
            Get
                Return LanguageChoices.FirstOrDefault(Function(c) c.Key = LocalizationService.LanguageMode)
            End Get
            Set(value As LanguageChoice)
                If value Is Nothing OrElse value.Key = LocalizationService.LanguageMode Then Return
                LocalizationService.LanguageMode = value.Key
                AppSettingsService.Current.LanguageMode = value.Key
                AppSettingsService.Save()
                RaisePropertyChanged()
                RefreshLocalizedText()
            End Set
        End Property

        ''' <summary>Meldet die Texte neu, die im Code gebaut werden. Eine Meldung in der Fussleiste
        ''' wird geleert statt uebersetzt: sie gehoert zu einem Vorgang, der vorbei ist.</summary>
        Private Sub RefreshLocalizedText()
            For Each choice In LanguageChoices
                choice.RefreshText()
            Next
            For Each choice In FontSizeChoices
                choice.RefreshText()
            Next
            For Each row In ScreenScales
                row.RefreshText()
            Next
            For Each choice In ReplayGainChoices
                choice.RefreshText()
            Next
            RaisePropertyChanged(NameOf(ReplayGainPreampText))
            RaisePropertyChanged(NameOf(AudioBackendText))
            RaisePropertyChanged(NameOf(FfmpegText))
            RaisePropertyChanged(NameOf(CdParanoiaText))
            RaisePropertyChanged(NameOf(CurrentDetail))
            StatusText = String.Empty
        End Sub

        Public ReadOnly Property SetFontSizeCommand As DelegateCommand
        Public ReadOnly Property SetAccentColorCommand As DelegateCommand
        Public ReadOnly Property SetAccentStrengthCommand As DelegateCommand

        ''' <summary>Die gewaehlte Akzentfarbe als Hex. Die Proben der Farbstaerke rechnen daraus ihre
        ''' Farbe und folgen so einem Wechsel der Akzentfarbe sofort.</summary>
        Public ReadOnly Property AccentColor As String
            Get
                Return AppSettingsService.Current.AccentColor
            End Get
        End Property

        ''' <summary>Welche Farbstaerke gewaehlt ist. Die Einstellungen setzen daran den Rahmen um den
        ''' gewaehlten Knopf.</summary>
        Public ReadOnly Property IsAccentStrength100 As Boolean
            Get
                Return AppSettingsService.Current.AccentStrength = 100
            End Get
        End Property
        Public ReadOnly Property IsAccentStrength75 As Boolean
            Get
                Return AppSettingsService.Current.AccentStrength = 75
            End Get
        End Property
        Public ReadOnly Property IsAccentStrength50 As Boolean
            Get
                Return AppSettingsService.Current.AccentStrength = 50
            End Get
        End Property
        Public ReadOnly Property IsAccentStrength25 As Boolean
            Get
                Return AppSettingsService.Current.AccentStrength = 25
            End Get
        End Property
        Public ReadOnly Property IsAccentStrength0 As Boolean
            Get
                Return AppSettingsService.Current.AccentStrength = 0
            End Get
        End Property
        Public ReadOnly Property SetThemeModeCommand As DelegateCommand
        Public ReadOnly Property SetWindowButtonsSideCommand As DelegateCommand

        ''' <summary>Welches der vier Erscheinungsbilder gewaehlt ist. Die Einstellungen setzen
        ''' daran den Rahmen um das gewaehlte Bild.</summary>
        Public ReadOnly Property IsDarkThemeMode As Boolean
            Get
                Return ThemeService.Current = "Dark"
            End Get
        End Property

        Public ReadOnly Property IsGrayDarkThemeMode As Boolean
            Get
                Return ThemeService.Current = "GrayDark"
            End Get
        End Property

        Public ReadOnly Property IsGrayLightThemeMode As Boolean
            Get
                Return ThemeService.Current = "GrayLight"
            End Get
        End Property

        Public ReadOnly Property IsBlueGrayThemeMode As Boolean
            Get
                Return ThemeService.Current = "BlueGray"
            End Get
        End Property

        ' Die Seite der Fensterknoepfe

        ''' <summary>Wo die Fensterknoepfe sitzen und in welcher Reihenfolge. Keine Bindung im
        ''' XAML, sondern das Signal fuer MainWindow: daran haengen Ausrichtung, Rand, die
        ''' Reihenfolge der Knoepfe und die Seite des Namenszugs - das laesst sich nicht an eine
        ''' einzelne Eigenschaft binden. Uebernommen aus FerrumPix.</summary>
        Public ReadOnly Property WindowButtonLayout As WindowButtonLayout
            Get
                Return WindowButtonSideService.Resolve(AppSettingsService.Current.WindowButtonsSide)
            End Get
        End Property

        Public ReadOnly Property IsWindowButtonsSystem As Boolean
            Get
                Return AppSettingsService.Current.WindowButtonsSide = WindowButtonSideService.SideSystem
            End Get
        End Property

        Public ReadOnly Property IsWindowButtonsLeft As Boolean
            Get
                Return AppSettingsService.Current.WindowButtonsSide = WindowButtonSideService.SideLeft
            End Get
        End Property

        Public ReadOnly Property IsWindowButtonsRight As Boolean
            Get
                Return AppSettingsService.Current.WindowButtonsSide = WindowButtonSideService.SideRight
            End Get
        End Property

        ''' <summary>True, sobald ein Faktor verstellt wurde. Die Einstellungen zeigen daraufhin
        ''' den Hinweis, dass es erst beim naechsten Start wirkt.</summary>
        Public ReadOnly Property IsRestartNeeded As Boolean
            Get
                Return _restartNeeded
            End Get
        End Property

        Private Sub SetFontSizeOffset(offset As Integer)
            Dim normalized = FontScaleService.Normalize(offset)
            AppSettingsService.Current.FontSizeOffset = normalized
            FontScaleService.Apply(normalized)
            For Each choice In FontSizeChoices
                choice.IsActive = choice.Offset = normalized
            Next
        End Sub

        ''' <summary>Wechselt das Erscheinungsbild. Es wirkt sofort: die Farben stehen in
        ''' Ressourcen, aus denen jede Ansicht ueber DynamicResource liest. Gespeichert wird - wie
        ''' bei Schriftgrad und Akzentfarbe - beim Schliessen der Einstellungen.</summary>
        Private Sub SetThemeMode(mode As String)
            Dim normalized = ThemeService.Normalize(mode)
            AppSettingsService.Current.ThemeMode = normalized
            ThemeService.Apply(normalized)
            For Each name In {NameOf(IsDarkThemeMode), NameOf(IsGrayDarkThemeMode), NameOf(IsGrayLightThemeMode), NameOf(IsBlueGrayThemeMode)}
                RaisePropertyChanged(name)
            Next
        End Sub

        ''' <summary>Stellt die Seite der Fensterknoepfe um. Wirkt sofort: das Fenster haengt an
        ''' <see cref="WindowButtonLayout"/> und setzt Knoepfe und Namenszug um, sobald die
        ''' Aenderung gemeldet ist. Geschrieben wird - wie bei Erscheinungsbild, Schriftgrad und
        ''' Akzentfarbe - beim Schliessen der Einstellungen.</summary>
        Private Sub SetWindowButtonsSide(mode As String)
            Dim normalized = AppSettingsService.NormalizeWindowButtonsSide(mode)
            If AppSettingsService.Current.WindowButtonsSide = normalized Then Return
            AppSettingsService.Current.WindowButtonsSide = normalized
            For Each name In {NameOf(IsWindowButtonsSystem), NameOf(IsWindowButtonsLeft),
                              NameOf(IsWindowButtonsRight), NameOf(WindowButtonLayout)}
                RaisePropertyChanged(name)
            Next
        End Sub

        Private Sub SetAccentColor(hexColor As String)
            Dim normalized = AccentColorService.Normalize(hexColor)
            AppSettingsService.Current.AccentColor = normalized
            AccentColorService.Apply(normalized, AppSettingsService.Current.AccentStrength)
            For Each choice In AccentChoices
                choice.IsActive = String.Equals(choice.HexColor, normalized, StringComparison.OrdinalIgnoreCase)
            Next
            RaisePropertyChanged(NameOf(AccentColor))
        End Sub

        ''' <summary>Wirkt sofort; geschrieben wird wie bei der Akzentfarbe beim Schliessen der
        ''' Einstellungen.</summary>
        Private Sub SetAccentStrength(strength As Integer)
            Dim normalized = AccentColorService.NormalizeStrength(strength)
            AppSettingsService.Current.AccentStrength = normalized
            AccentColorService.Apply(AppSettingsService.Current.AccentColor, normalized)
            For Each name In {NameOf(IsAccentStrength100), NameOf(IsAccentStrength75), NameOf(IsAccentStrength50),
                              NameOf(IsAccentStrength25), NameOf(IsAccentStrength0)}
                RaisePropertyChanged(name)
            Next
        End Sub

        Private Sub BuildAppearanceChoices()
            For offset = -2 To 6
                FontSizeChoices.Add(New FontSizeChoice(offset))
            Next
            For Each hexColor In AccentColorService.Palette
                AccentChoices.Add(New AccentChoice(hexColor))
            Next

            Dim settings = AppSettingsService.Current
            For Each choice In FontSizeChoices
                choice.IsActive = choice.Offset = settings.FontSizeOffset
            Next
            For Each choice In AccentChoices
                choice.IsActive = String.Equals(choice.HexColor, settings.AccentColor, StringComparison.OrdinalIgnoreCase)
            Next
        End Sub

        ''' <summary>Meldet die angeschlossenen Bildschirme. Wird vom Fenster gerufen, sobald es
        ''' steht: Avalonia kennt sie erst dann. Vorhandene Faktoren aus den Einstellungen werden
        ''' uebernommen, unbekannte Bildschirme fangen bei 1,0 an.</summary>
        Public Sub SetScreens(screens As IEnumerable(Of (Name As String, Description As String)))
            ScreenScales.Clear()
            If screens Is Nothing Then Return

            Dim stored = AppSettingsService.Current.ApplicationScaleFactors
            For Each screen In screens
                Dim name = AppSettingsService.NormalizeScreenName(screen.Name)
                If String.IsNullOrEmpty(name) Then Continue For
                Dim known = stored.FirstOrDefault(Function(f) String.Equals(f.ScreenName, name, StringComparison.Ordinal))
                Dim row = New ScreenScaleRow(name, screen.Description, If(known Is Nothing, 1.0, known.Scale))
                AddHandler row.PropertyChanged, AddressOf OnScreenScaleChanged
                ScreenScales.Add(row)
            Next

            RaisePropertyChanged(NameOf(AreScreenScalesVisible))
        End Sub

        ''' <summary>Die Vergroesserung steht nur unter Linux in den Einstellungen. Unter Windows
        ''' und macOS skaliert Avalonia von sich aus je Bildschirm; ein Regler, der dort nichts
        ''' bewirkt, ist schlimmer als keiner.</summary>
        Public ReadOnly Property AreScreenScalesVisible As Boolean
            Get
                Return OperatingSystem.IsLinux() AndAlso ScreenScales.Count > 0
            End Get
        End Property

        Private Sub OnScreenScaleChanged(sender As Object, e As ComponentModel.PropertyChangedEventArgs)
            If Not String.Equals(e.PropertyName, NameOf(ScreenScaleRow.Scale), StringComparison.Ordinal) Then Return

            AppSettingsService.Current.ApplicationScaleFactors =
                ScreenScales.Select(Function(r) New ScreenScaleSetting With {
                    .ScreenName = r.ScreenName,
                    .Scale = r.Scale}).ToList()

            If _restartNeeded Then Return
            _restartNeeded = True
            RaisePropertyChanged(NameOf(IsRestartNeeded))
        End Sub

        ''' <summary>Die laufende Fassung, so wie sie auch auf dem Paket steht. Sie kommt aus
        ''' -p:InformationalVersion, das FerrumBuild/FerrumKix/package.sh aus der Datei VERSION speist - mit
        ''' dem Paketstand ("0.8.1-3"), den die vierstellige Assembly-Nummer nicht traegt. Aus
        ''' einem Bau ohne diesen Schalter faellt die Nummer aus dem Projekt zurueck.</summary>
        Public ReadOnly Property DisplayVersion As String
            Get
                Dim asm = Reflection.Assembly.GetExecutingAssembly()
                Dim informational = asm.GetCustomAttribute(Of Reflection.AssemblyInformationalVersionAttribute)()?.InformationalVersion
                If String.IsNullOrWhiteSpace(informational) Then
                    Dim version = asm.GetName().Version
                    Return If(version Is Nothing, "0.0.0", $"{version.Major}.{version.Minor}.{version.Build}")
                End If
                ' Ohne gesetzte InformationalVersion haengt der Compiler "+<commit-sha>" an.
                Dim plus = informational.IndexOf("+"c)
                Return If(plus >= 0, informational.Substring(0, plus), informational)
            End Get
        End Property

        ''' <summary>Die veroeffentlichte Nummer, wenn sie sich von der laufenden unterscheidet -
        ''' sonst leer.</summary>
        Public ReadOnly Property AvailableVersion As String
            Get
                Return _availableVersion
            End Get
        End Property

        ''' <summary>Steuert den Hinweis neben der Versionsangabe.</summary>
        Public ReadOnly Property IsUpdateAvailable As Boolean
            Get
                Return _availableVersion.Length > 0
            End Get
        End Property

        ''' <summary>Fragt beim Oeffnen der Einstellungen einmal nach, welche Fassung
        ''' veroeffentlicht ist. Weicht sie von der laufenden ab, erscheint der Hinweis neben der
        ''' Versionsangabe.
        '''
        ''' <para>Einmal je Sitzung, und nur nach einer Antwort, die ankam: scheitert der Abruf,
        ''' bleibt die Sperre offen, damit ein spaeteres Oeffnen es noch einmal versuchen kann.
        ''' Gescheitert wird still - es gibt nichts anzuzeigen und nichts zu melden. Uebernommen
        ''' aus FerrumPix.</para></summary>
        Public Async Sub BeginUpdateCheck()
            If _updateCheckDone OrElse _updateCheckRunning Then Return
            _updateCheckRunning = True
            Try
                Dim published = Await UpdateCheckService.FetchLatestVersionAsync(_shutdown.Token)
                ' Leer heisst: keine brauchbare Antwort. Dann bleibt die Sperre offen.
                If published.Length = 0 Then Return
                _updateCheckDone = True
                Dim other = If(UpdateCheckService.IsDifferent(published, DisplayVersion), published, "")
                If String.Equals(other, _availableVersion, StringComparison.Ordinal) Then Return
                _availableVersion = other
                RaisePropertyChanged(NameOf(AvailableVersion))
                RaisePropertyChanged(NameOf(IsUpdateAvailable))
            Catch ex As Exception
                ' Ein Async Sub reicht Ausnahmen an niemanden weiter - unbehandelt beendet das die App.
                DiagnosticLogService.LogException("MainWindowViewModel.BeginUpdateCheck", ex)
            Finally
                _updateCheckRunning = False
            End Try
        End Sub

        Public ReadOnly Property SettingsFilePath As String
            Get
                Return AppSettingsService.SettingsPath
            End Get
        End Property

        Public ReadOnly Property PlaylistFilePath As String
            Get
                Return PlaylistStore.PlaylistPath
            End Get
        End Property

        ''' <summary>Ob libmpv gefunden wurde. Ohne sie spielt die Anwendung nichts ab, und das
        ''' will man in den Einstellungen ablesen koennen statt an einem stummen Knopf.</summary>
        Public ReadOnly Property AudioBackendText As String
            Get
                Return LocalizationService.T(If(MpvInterop.IsAvailable(), "libmpv gefunden", "libmpv fehlt"))
            End Get
        End Property

        ''' <summary>Zeigt in den Einstellungen, ob FFmpeg für die Konvertierung verfügbar ist.</summary>
        Public ReadOnly Property FfmpegText As String
            Get
                Return LocalizationService.T(If(AudioConversionService.IsFfmpegAvailable(), "FFmpeg gefunden", "FFmpeg fehlt"))
            End Get
        End Property

        ''' <summary>Zeigt in den Einstellungen, ob cdparanoia zum Auslesen von Audio-CDs verfügbar ist.</summary>
        Public ReadOnly Property CdParanoiaText As String
            Get
                Return LocalizationService.T(If(AudioConversionService.IsCdParanoiaAvailable(), "cdparanoia gefunden", "cdparanoia fehlt"))
            End Get
        End Property

        Public Property StatusText As String
            Get
                Return _statusText
            End Get
            Set(value As String)
                SetField(_statusText, If(value, String.Empty))
            End Set
        End Property

        ''' <summary>Nimmt die Statuszeile weg.
        '''
        ''' <para>Beim Wechsel des Bereichs faellig: eine Meldung wie "Audio-CD erkannt: …" gehoert
        ''' zu dem, was gerade getan wurde, und nicht zu dem, was man als Naechstes ansieht. Sie
        ''' stehen zu lassen sieht aus, als gehoerte sie zur neuen Ansicht.</para></summary>
        Public Sub ClearStatus()
            StatusText = String.Empty
        End Sub

        Public Property SidePanelWidth As Double
            Get
                Return _sidePanelWidth
            End Get
            Set(value As Double)
                If SetField(_sidePanelWidth, Math.Clamp(value, 220, 520)) Then RaisePropertyChanged(NameOf(CoverSize))
            End Set
        End Property

        ''' <summary>Die Kantenlaenge des Titelbildes. Ausgerechnet und nicht aus dem Layout
        ''' abgelesen: ein Element, das seine Hoehe aus der eigenen Breite bezieht, misst sich im
        ''' Layout-Durchlauf selbst und stoesst ihn dabei erneut an. Abgezogen wird der Rand der
        ''' Spalte, zweimal 22 Punkte.</summary>
        Public ReadOnly Property CoverSize As Double
            Get
                Return Math.Max(0, _sidePanelWidth - 44)
            End Get
        End Property

        ' Der laufende Titel

        Public ReadOnly Property CurrentTrack As Track
            Get
                Return _currentTrack
            End Get
        End Property

        Public ReadOnly Property CurrentCover As Bitmap
            Get
                Return _currentCover
            End Get
        End Property

        Public ReadOnly Property HasCover As Boolean
            Get
                Return _currentCover IsNot Nothing
            End Get
        End Property

        Public ReadOnly Property CurrentTitle As String
            Get
                Return If(_currentTrack Is Nothing, String.Empty, _currentTrack.ShortTitle)
            End Get
        End Property

        Public ReadOnly Property CurrentArtist As String
            Get
                Return If(_currentTrack Is Nothing, String.Empty, _currentTrack.Artist)
            End Get
        End Property

        Public ReadOnly Property CurrentAlbum As String
            Get
                Return If(_currentTrack Is Nothing, String.Empty, _currentTrack.Album)
            End Get
        End Property

        Public ReadOnly Property CurrentDetail As String
            Get
                Return If(_currentTrack Is Nothing, String.Empty, _currentTrack.DetailText)
            End Get
        End Property

        ''' <summary>Das Jahr unter dem Titelbild. Ohne Jahresangabe bleibt die Zeile leer und
        ''' verschwindet, statt eine Null zu zeigen.</summary>
        Public ReadOnly Property CurrentYearText As String
            Get
                If _currentTrack Is Nothing OrElse _currentTrack.Year <= 0 Then Return String.Empty
                Return _currentTrack.Year.ToString(CultureInfo.InvariantCulture)
            End Get
        End Property

        Public ReadOnly Property HasCurrentYear As Boolean
            Get
                Return CurrentYearText.Length > 0
            End Get
        End Property

        Public ReadOnly Property HasCurrentTrack As Boolean
            Get
                Return _currentTrack IsNot Nothing
            End Get
        End Property

        ' Transport

        Public Property PositionSeconds As Double
            Get
                Return _positionSeconds
            End Get
            Set(value As Double)
                _mpris?.UpdatePosition(value)
                If SetField(_positionSeconds, value) Then RaisePropertyChanged(NameOf(PositionText))
            End Set
        End Property

        Public Property DurationSeconds As Double
            Get
                Return _durationSeconds
            End Get
            Set(value As Double)
                If SetField(_durationSeconds, value) Then RaisePropertyChanged(NameOf(DurationText))
            End Set
        End Property

        Public ReadOnly Property PositionText As String
            Get
                Return Track.FormatDuration(_positionSeconds)
            End Get
        End Property

        Public ReadOnly Property DurationText As String
            Get
                Return Track.FormatDuration(_durationSeconds)
            End Get
        End Property

        Public Property IsPlaying As Boolean
            Get
                Return _isPlaying
            End Get
            Private Set(value As Boolean)
                If SetField(_isPlaying, value) Then RaisePropertyChanged(NameOf(PlayPauseIconSource))
            End Set
        End Property

        Public ReadOnly Property PlayPauseIconSource As String
            Get
                Return If(_isPlaying,
                          "avares://FerrumKix/Assets/Icons/phosphor/regular/pause.svg",
                          "avares://FerrumKix/Assets/Icons/phosphor/regular/play.svg")
            End Get
        End Property

        Public Property Volume As Double
            Get
                Return _volume
            End Get
            Set(value As Double)
                Dim clamped = Math.Clamp(value, 0, 100)
                If Not SetField(_volume, clamped) Then Return
                RaisePropertyChanged(NameOf(VolumeIconSource))
                ' Ferngesteuert geht die Lautstaerke ans Geraet und wird NICHT gemerkt: gemerkt
                ' gehoert die der oertlichen Wiedergabe, sonst truege sie beim naechsten Start den
                ' Stand eines fremden Geraets.
                If RemoteSetVolume(clamped) Then Return
                _player.SetVolume(clamped)
                AppSettingsService.Current.Volume = clamped
            End Set
        End Property

        Public Property IsMuted As Boolean
            Get
                Return _isMuted
            End Get
            Set(value As Boolean)
                If Not SetField(_isMuted, value) Then Return
                RaisePropertyChanged(NameOf(VolumeIconSource))
                If RemoteSetMuted(value) Then Return
                _player.SetMuted(value)
                AppSettingsService.Current.Muted = value
            End Set
        End Property

        ''' <summary>Das Lautsprechersymbol folgt der Lautstaerke. Stumm und "auf null gedreht"
        ''' klingen gleich, sehen aber unterschiedlich aus, und das ist gewollt: nur eines von
        ''' beidem laesst sich mit einem Klick rueckgaengig machen.</summary>
        Public ReadOnly Property VolumeIconSource As String
            Get
                If _isMuted Then Return "avares://FerrumKix/Assets/Icons/phosphor/regular/speaker-x.svg"
                If _volume < 1 Then Return "avares://FerrumKix/Assets/Icons/phosphor/regular/speaker-x.svg"
                If _volume < 50 Then Return "avares://FerrumKix/Assets/Icons/phosphor/regular/speaker-low.svg"
                Return "avares://FerrumKix/Assets/Icons/phosphor/regular/speaker-high.svg"
            End Get
        End Property

        Public Property IsShuffle As Boolean
            Get
                Return _isShuffle
            End Get
            Set(value As Boolean)
                If Not SetField(_isShuffle, value) Then Return
                AppSettingsService.Current.Shuffle = value
                If RemoteSetShuffle(value) Then Return
                RebuildPlayOrder()
                RebuildLyrionPlayOrder()
                RebuildAudioCdPlayOrder()
                RebuildRows()
                ' Die automatische Angleichung haengt an der Reihenfolge.
                ApplyReplayGain()
            End Set
        End Property

        Public Property Repeat As RepeatMode
            Get
                Return _repeat
            End Get
            Set(value As RepeatMode)
                If Not SetField(_repeat, value) Then Return
                AppSettingsService.Current.RepeatMode = CInt(value)
                RaisePropertyChanged(NameOf(RepeatIconSource))
                RaisePropertyChanged(NameOf(IsRepeatActive))
                RemoteSetRepeat(value)
            End Set
        End Property

        Public ReadOnly Property IsRepeatActive As Boolean
            Get
                Return _repeat <> RepeatMode.Off
            End Get
        End Property

        Public ReadOnly Property RepeatIconSource As String
            Get
                Return If(_repeat = RepeatMode.Single,
                          "avares://FerrumKix/Assets/Icons/phosphor/regular/repeat-once.svg",
                          "avares://FerrumKix/Assets/Icons/phosphor/regular/repeat.svg")
            End Get
        End Property

        Private Sub CycleRepeat()
            Select Case _repeat
                Case RepeatMode.Off : Repeat = RepeatMode.All
                Case RepeatMode.All : Repeat = RepeatMode.Single
                Case Else : Repeat = RepeatMode.Off
            End Select
        End Sub

        ' Wiedergabe

        ''' <summary>Spielt einen gezielt gewaehlten Titel: Doppelklick, Aufruf, "Oeffnen mit". Laesst
        ''' er sich nicht oeffnen, bleibt es dabei - die Wiedergabe springt dann nicht ungefragt auf
        ''' einen anderen.</summary>
        Public Sub Play(track As Track)
            If Not _lyrionTracks.Contains(track) Then
                _lyrionTracks.Clear()
                ' Mit den Titeln faellt auch ihre Reihenfolge. Sonst gibt LyrionPlayOrder weiter
                ' eine Warteschlange aus, die niemand mehr spielt, und der Lyrion-Bereich springt
                ' beim naechsten Blick darauf in ein Album, das gar nicht mehr laeuft.
                If _lyrionPlayOrder.Count > 0 Then
                    _lyrionPlayOrder = New List(Of Track)()
                    RaiseEvent LyrionPlayOrderChanged(_lyrionPlayOrder.AsReadOnly())
                End If
            End If
            _consecutiveFailures = 0
            PlayCore(track, skipDirection:=0)
        End Sub

        Public Sub PlayLyrionAlbum(tracks As IEnumerable(Of Track), selected As Track)
            Dim queue = If(tracks, Enumerable.Empty(Of Track)()).Where(Function(track) track IsNot Nothing).ToList()
            If selected Is Nothing OrElse Not queue.Contains(selected) Then Return
            _lyrionTracks.Clear()
            _lyrionTracks.AddRange(queue)
            ' Erst spielen, dann die Reihenfolge bilden: bei zufaelliger Reihenfolge zieht sie den
            ' LAUFENDEN Titel nach vorn, und der ist bis zum Play noch der vorige.
            Play(selected)
            RebuildLyrionPlayOrder()
        End Sub

        ''' <summary>Blendet den Titel in der Liste ein und laesst die Ansicht darauf springen.
        ''' Das Ereignis bleibt bei der Ansicht, weil nur sie weiss, welches ListBox-Steuerelement
        ''' gerade den sichtbaren Bereich besitzt.</summary>
        Public Sub FocusTrackInPlaylist(track As Track)
            If track Is Nothing OrElse (Not _tracks.Contains(track) AndAlso Not _audioCdTracks.Contains(track)) Then Return
            SelectedPlaylist = If(track.IsAudioCdTrack, PlaylistKind.AudioCd, PlaylistKind.Files)
            If _collapsedFolders.Remove(track.FolderPath) Then RebuildRows()
            RaiseEvent PlaylistFocusRequested(track)
        End Sub

        ''' <param name="skipDirection">Wohin es geht, wenn sich der Titel nicht oeffnen laesst:
        ''' +1 weiter, -1 zurueck, 0 gar nicht. Siehe <see cref="HandleUnplayableTrack"/>.</param>
        Private Sub PlayCore(track As Track, skipDirection As Integer)
            If track Is Nothing Then Return

            ' Derselbe Titel von vorn (Wiederholen eines Titels) aendert an den Angaben nichts;
            ' MPRIS erfaehrt davon nur ueber Seeked.
            Dim restarting = Object.ReferenceEquals(track, _currentTrack) AndAlso Not _isStopped

            ' Ab hier hoert man wieder DIESE Wiedergabe - ein eingestelltes Lyrion-Geraet bekommt
            ' die Transportleiste dann nicht mehr, sonst ginge der Anhalten-Knopf dorthin, waehrend
            ' hier eine CD laeuft.
            LocalPlaybackTookOver()
            _currentTrack = track
            RaisePropertyChanged(NameOf(IsPlayingLyrion))
            If _lyrionTracks.Contains(track) Then RaiseEvent LyrionCurrentTrackChanged(track)
            _skipDirection = skipDirection
            _isStopped = False
            RaiseCurrentTrackChanged()
            UpdatePlayingRow()
            FocusTrackInPlaylist(track)

            ' Laufzeit und Stelle gehoeren zum alten Titel. Sie stehen zu lassen, bis mpv das erste
            ' Mal meldet, zeigte den Balken des vorigen Titels ueber dem neuen.
            PositionSeconds = 0
            DurationSeconds = track.DurationSeconds
            _audioCdTimeOffset = Nothing
            _audioCdPlaybackLoaded = Not track.IsAudioCdTrack AndAlso Not track.IsCueTrack

            LoadIntoPlayer(track)
            _player.Play()
            IsPlaying = True

            ' Die Adresse eines Lyrion-Streams steht in keiner gespeicherten Liste und liesse
            ' sich beim naechsten Start zu keiner Zeile machen. Dann bleibt der zuletzt gespielte
            ' oertliche Titel stehen, und das Fortsetzen landet wieder dort.
            If Not _lyrionTracks.Contains(track) Then
                AppSettingsService.Current.LastTrackPath = track.Identity
                AppSettingsService.Current.LastPositionSeconds = 0
            End If
            LoadCoverAsync(track)
            If restarting Then _mpris?.NotifySeeked(0)
            PublishMpris()
        End Sub

        ''' <summary>Gibt mpv den Titel. Ein CUE-Titel geht mit seinem Bereich in der Datei.</summary>
        Private Sub LoadIntoPlayer(track As Track)
            _player.Load(track.FilePath, force:=True, startSeconds:=track.StartSeconds, endSeconds:=track.EndSeconds)
        End Sub

        Private Sub TogglePlayPause()
            ' Ferngesteuert? Dann gehoert der Knopf dem Geraet. Diese Pruefung steht in JEDER
            ' Einsprungstelle der Transportsteuerung ganz vorn.
            If RemoteTogglePlayPause() Then Return
            If _currentTrack Is Nothing Then
                Dim first = FirstPlayableTrack()
                If first Is Nothing Then Return
                Play(first)
                Return
            End If

            ' Nach einem Stop ist bei mpv nichts mehr geladen. Ein Pausenwechsel liefe dann ins
            ' Leere, und der Knopf saehe aus, als haenge er.
            If _player.LoadedPath Is Nothing Then
                ' Und er faengt mit dem an, was auf dem Schirm steht. Wer nach dem Anhalten ein
                ' anderes Album aufschlaegt und auf Wiedergabe drueckt, meint dieses - nicht das,
                ' was zuletzt lief. Steht nichts anderes da, bleibt es beim bisherigen Titel.
                Dim wanted = StartTrackAfterStop()
                If wanted Is Nothing Then
                    Play(_currentTrack)
                ElseIf _visibleLyrionTracks.Contains(wanted) Then
                    ' Ein Lyrion-Album wird als Ganzes uebernommen, sonst bliebe die
                    ' Abspielreihenfolge die des vorigen.
                    PlayLyrionAlbum(_visibleLyrionTracks, wanted)
                Else
                    Play(wanted)
                End If
                Return
            End If

            _player.TogglePause()
        End Sub

        ''' <summary>Womit der Wiedergabeknopf nach einem Halt anfangen soll, oder Nothing, wenn es
        ''' beim bisherigen Titel bleiben darf.
        '''
        ''' <para>Vorrang hat eine offene Lyrion-Titelliste: sie ist das, was gerade zu sehen ist.
        ''' Sonst zaehlt die gewaehlte Wiedergabeliste. Gehoert der bisherige Titel ohnehin dazu,
        ''' aendert sich nichts - ein Halt mitten im Album und ein Druck auf Wiedergabe soll
        ''' denselben Titel wieder aufnehmen und nicht ans Listenende springen.</para></summary>
        Private Function StartTrackAfterStop() As Track
            If _visibleLyrionTracks.Count > 0 Then
                If _currentTrack IsNot Nothing AndAlso _visibleLyrionTracks.Contains(_currentTrack) Then Return Nothing
                Return _visibleLyrionTracks.FirstOrDefault(AddressOf IsPlayable)
            End If

            Dim order = If(_selectedPlaylist = PlaylistKind.AudioCd, _audioCdPlayOrder, _playOrder)
            If _currentTrack IsNot Nothing AndAlso order.Contains(_currentTrack) Then Return Nothing
            Return order.FirstOrDefault(AddressOf IsPlayable)
        End Function

        ''' <summary>Die Lyrion-Ansicht meldet, welche Titelliste sie zeigt. Eine leere Liste
        ''' heisst: es steht keine offen, etwa weil das Albengitter zu sehen ist oder der Bereich
        ''' geschlossen wurde.</summary>
        Public Sub SetVisibleLyrionTracks(tracks As IEnumerable(Of Track))
            _visibleLyrionTracks = If(tracks, Enumerable.Empty(Of Track)()).Where(Function(track) track IsNot Nothing).ToList()
        End Sub

        Private Sub StopPlayback()
            If RemoteStop() Then Return
            _player.Stop()
            IsPlaying = False
            _isStopped = True
            PositionSeconds = 0
            PublishMpris()
        End Sub

        ''' <summary>Der naechste Titel. <paramref name="userRequested"/> unterscheidet den Klick
        ''' vom Ende eines Titels: nur beim Ende gilt "einzelnen Titel wiederholen", sonst kaeme
        ''' man mit dem Knopf nie weiter.</summary>
        Private Sub PlayNext(userRequested As Boolean)
            If RemoteNext() Then Return
            If _repeat = RepeatMode.Single AndAlso Not userRequested AndAlso _currentTrack IsNot Nothing Then
                PlayCore(_currentTrack, skipDirection:=0)
                Return
            End If

            ' Am Ende angekommen: ohne Wiederholung endet die Wiedergabe hier, statt wieder von
            ' vorn zu beginnen - von selbst neu anzufangen hat niemand verlangt. Der Knopf darf
            ' dagegen immer herum.
            Dim [next] = FindNeighbour(1, wrap:=userRequested OrElse _repeat <> RepeatMode.Off)
            If [next] Is Nothing Then
                If Not userRequested Then StopPlayback()
                Return
            End If
            PlayCore([next], skipDirection:=1)
        End Sub

        ''' <summary>Der vorige Titel. Laeuft der aktuelle schon laenger als drei Sekunden, springt
        ''' der Knopf zunaechst an dessen Anfang. So wie an jeder Anlage.</summary>
        Private Sub PlayPrevious()
            If RemotePrevious() Then Return
            If _currentTrack IsNot Nothing AndAlso _positionSeconds > 3 Then
                SeekTo(0)
                Return
            End If

            Dim previous = FindNeighbour(-1, wrap:=True)
            If previous Is Nothing Then Return
            PlayCore(previous, skipDirection:=-1)
        End Sub

        Public Sub SeekTo(seconds As Double)
            If RemoteSeek(seconds) Then Return
            If _currentTrack Is Nothing Then Return

            ' Bei einer Audio-CD rechnet die Anzeige in TITELZEIT, mpv aber in DISC-ZEIT: die CD
            ' laeuft als ganze Scheibe mit start=#N, und time-pos zaehlt vom Anfang der Scheibe.
            ' OnTimeReported zieht dafuer _audioCdTimeOffset ab - beim Suchlauf muss derselbe
            ' Betrag wieder drauf.
            '
            ' Ohne das landete ein Klick bei 0:30 im dritten Titel bei Sekunde 30 der SCHEIBE,
            ' also mitten im ersten. Die Anzeige rechnete danach 30 minus Titelanfang, bekam eine
            ' negative Zahl, klemmte sie auf 0 - und die Laufleiste stand auf 0:00 fest, bis die
            ' Wiedergabe den Titelanfang wieder erreicht haette.
            Dim target = seconds
            If _currentTrack.IsAudioCdTrack Then
                Dim titleDuration = Math.Max(0, _currentTrack.DurationSeconds)
                If titleDuration > 0 Then target = Math.Clamp(target, 0, titleDuration)
                target += If(_audioCdTimeOffset.HasValue, _audioCdTimeOffset.Value, 0)
            ElseIf _currentTrack.IsCueTrack Then
                ' Dasselbe beim CUE-Titel: mpv zaehlt in der ganzen Datei, die Anzeige im Titel.
                Dim titleDuration = Math.Max(0, _currentTrack.DurationSeconds)
                If titleDuration > 0 Then target = Math.Clamp(target, 0, titleDuration)
                target += _currentTrack.StartSeconds
            End If

            _player.Seek(target)
            PositionSeconds = seconds
            _mpris?.NotifySeeked(seconds)
        End Sub

        ''' <summary>Die Abspielreihenfolge ohne die Titel, die nicht dran kommen.</summary>
        Private Function PlayableOrder() As List(Of Track)
            Return CurrentPlayOrder().Where(AddressOf IsPlayable).ToList()
        End Function

        ''' <summary>Dran kommt ein Titel, der angehakt ist und dessen Datei nicht als fehlend gilt.
        ''' Ein Titel ohne Zeile in der Wiedergabeliste kommt aus dem Lyrion-Bereich; fuer ihn
        ''' entscheidet der Satz der abgewaehlten Titel.</summary>
        Private Function IsPlayable(track As Track) As Boolean
            Dim row As PlaylistTrackRow = Nothing
            If Not _rowsByTrack.TryGetValue(track, row) Then Return IsLyrionTrackEnabled(track)
            Return row.IsEnabled AndAlso Not row.IsMissing
        End Function

        ''' <summary>Ob ein Lyrion-Titel bei der Wiedergabe in FerrumKix drankommt. Ohne Eintrag
        ''' kommt er dran - abgewaehlt wird gemerkt, angehakt ist der Normalfall.</summary>
        Public Function IsLyrionTrackEnabled(track As Track) As Boolean
            If track Is Nothing OrElse String.IsNullOrEmpty(track.FilePath) Then Return True
            Return Not _lyrionDisabledTracks.Contains(track.FilePath)
        End Function

        ''' <summary>Setzt den Haken eines Lyrion-Titels. Der LAUFENDE Titel wird davon nicht
        ''' angehalten: der Haken sagt, was noch drankommt, und nicht, was gerade zu hoeren ist -
        ''' genauso wie in der Wiedergabeliste.</summary>
        Public Sub SetLyrionTrackEnabled(track As Track, enabled As Boolean)
            If track Is Nothing OrElse String.IsNullOrEmpty(track.FilePath) Then Return
            If enabled Then
                _lyrionDisabledTracks.Remove(track.FilePath)
            Else
                _lyrionDisabledTracks.Add(track.FilePath)
            End If
        End Sub

        Private Function FirstPlayableTrack() As Track
            Dim order = PlayableOrder()
            Return If(order.Count = 0, Nothing, order(0))
        End Function

        ''' <summary>Der naechste Titel, der dran kommt, in <paramref name="direction"/> (+1 oder -1)
        ''' vom laufenden aus. Gezaehlt wird in der VOLLEN Abspielreihenfolge und nicht in einer
        ''' gefilterten: ist der laufende Titel selbst nicht mehr abspielbar - abgehakt, Datei weg -,
        ''' fehlt er in der gefilterten, und die Suche finge wieder vorn an.</summary>
        ''' <param name="wrap">Ob es ueber das Ende hinaus am anderen Ende weitergehen darf.</param>
        Private Function FindNeighbour(direction As Integer, wrap As Boolean) As Track
            Dim order = CurrentPlayOrder()
            Dim count = order.Count
            If count = 0 Then Return Nothing

            Dim start = If(_currentTrack Is Nothing, -1, order.IndexOf(_currentTrack))
            ' Rueckwaerts ohne laufenden Titel beginnt am Ende.
            If start < 0 AndAlso direction < 0 Then start = 0

            For stepCount = 1 To count
                Dim index = start + direction * stepCount
                If index < 0 OrElse index >= count Then
                    If Not wrap Then Return Nothing
                    index = ((index Mod count) + count) Mod count
                End If
                Dim candidate = order(index)
                If IsPlayable(candidate) Then Return candidate
            Next
            Return Nothing
        End Function

        ''' <summary>Der gerade gestartete Titel liess sich nicht oeffnen: die Datei fehlt
        ''' (<paramref name="missing"/>), oder mpv kann sie nicht lesen. Kam der Titel ueber
        ''' Weiter, Zurueck oder das Ende des vorigen, geht es in derselben Richtung weiter; war er
        ''' gezielt gewaehlt, bleibt die Wiedergabe stehen. Hoechstens
        ''' <see cref="MaxConsecutiveFailures"/> Mal hintereinander - eine Liste aus lauter
        ''' kaputten Dateien liefe sonst mit Wiederholen endlos im Kreis.</summary>
        Private Sub HandleUnplayableTrack(filePath As String, missing As Boolean)
            Dim track = _currentTrack
            If track Is Nothing OrElse _isStopped OrElse
               Not String.Equals(track.FilePath, filePath, StringComparison.Ordinal) Then Return

            If missing Then SetMissing(track, True)
            StatusText = LocalizationService.Format(
                If(missing, "Datei nicht gefunden: {0}", "Titel lässt sich nicht abspielen: {0}"), track.DisplayTitle)

            _consecutiveFailures += 1
            Dim direction = _skipDirection
            If direction <> 0 AndAlso _consecutiveFailures < MaxConsecutiveFailures Then
                Dim neighbour = FindNeighbour(direction, wrap:=direction < 0 OrElse _repeat <> RepeatMode.Off)
                If neighbour IsNot Nothing AndAlso Not Object.ReferenceEquals(neighbour, track) Then
                    PlayCore(neighbour, direction)
                    Return
                End If
            End If

            StopPlayback()
        End Sub

        Private Sub RebuildPlayOrder()
            If Not _isShuffle Then
                _playOrder = New List(Of Track)(_tracks)
                Return
            End If

            ' Fisher-Yates. Der laufende Titel bleibt vorn, damit das Einschalten von Zufall nicht
            ' mitten im Stueck den naechsten Titel unter dem Finger wegzieht.
            Dim shuffled = New List(Of Track)(_tracks)
            For index = shuffled.Count - 1 To 1 Step -1
                Dim swap = _shuffleRandom.Next(index + 1)
                Dim temporary = shuffled(index)
                shuffled(index) = shuffled(swap)
                shuffled(swap) = temporary
            Next

            If _currentTrack IsNot Nothing Then
                Dim position = shuffled.IndexOf(_currentTrack)
                If position > 0 Then
                    shuffled.RemoveAt(position)
                    shuffled.Insert(0, _currentTrack)
                End If
            End If

            _playOrder = shuffled
        End Sub

        Private Function CurrentPlayOrder() As List(Of Track)
            If _currentTrack IsNot Nothing AndAlso _lyrionTracks.Contains(_currentTrack) Then Return _lyrionPlayOrder
            If _currentTrack IsNot Nothing AndAlso _currentTrack.IsAudioCdTrack Then Return _audioCdPlayOrder
            Return If(_selectedPlaylist = PlaylistKind.AudioCd, _audioCdPlayOrder, _playOrder)
        End Function

        ''' <summary>Die Abspielreihenfolge der Audio-CD. Dieselbe Bauart wie bei Lyrion: ohne
        ''' Zufall die Reihenfolge der Scheibe, mit Zufall gemischt, und der LAUFENDE Titel bleibt
        ''' vorn - sonst zoege das Einschalten von Zufall mitten im Stueck den naechsten Titel
        ''' unter dem Finger weg.
        '''
        ''' <para>Ohne diese Liste gab CurrentPlayOrder die CD-Titel roh heraus, und der
        ''' Zufallsschalter blieb bei einer CD wirkungslos - Wiederholen dagegen wirkte, weil es
        ''' nicht an der Reihenfolge haengt, sondern am Umlauf in FindNeighbour.</para></summary>
        Private Sub RebuildAudioCdPlayOrder()
            _audioCdPlayOrder = New List(Of Track)(_audioCdTracks)
            If Not _isShuffle Then Return
            For index = _audioCdPlayOrder.Count - 1 To 1 Step -1
                Dim swap = _shuffleRandom.Next(index + 1)
                Dim temporary = _audioCdPlayOrder(index)
                _audioCdPlayOrder(index) = _audioCdPlayOrder(swap)
                _audioCdPlayOrder(swap) = temporary
            Next
            If _currentTrack IsNot Nothing Then
                Dim position = _audioCdPlayOrder.IndexOf(_currentTrack)
                If position > 0 Then
                    _audioCdPlayOrder.RemoveAt(position)
                    _audioCdPlayOrder.Insert(0, _currentTrack)
                End If
            End If
        End Sub

        Private Sub RebuildLyrionPlayOrder()
            _lyrionPlayOrder = New List(Of Track)(_lyrionTracks)
            If _isShuffle Then
                For index = _lyrionPlayOrder.Count - 1 To 1 Step -1
                    Dim swap = _shuffleRandom.Next(index + 1)
                    Dim temporary = _lyrionPlayOrder(index)
                    _lyrionPlayOrder(index) = _lyrionPlayOrder(swap)
                    _lyrionPlayOrder(swap) = temporary
                Next
                If _currentTrack IsNot Nothing Then
                    Dim position = _lyrionPlayOrder.IndexOf(_currentTrack)
                    If position > 0 Then
                        _lyrionPlayOrder.RemoveAt(position)
                        _lyrionPlayOrder.Insert(0, _currentTrack)
                    End If
                End If
            End If
            RaiseEvent LyrionPlayOrderChanged(_lyrionPlayOrder.AsReadOnly())
        End Sub

        ' Das Titelbild

        Private Sub LoadCoverAsync(track As Track)
            ' Eine Audio-CD traegt kein Bild in sich - es sei denn, die Erkennung hat eine Adresse
            ' dafuer hinterlegt. Dann gilt der gewoehnliche Weg fuer entfernte Bilder.
            If track.IsAudioCdTrack AndAlso String.IsNullOrWhiteSpace(track.RemoteCoverUrl) Then
                Interlocked.Increment(_coverRequest)
                _currentCover = Nothing
                RaisePropertyChanged(NameOf(CurrentCover))
                RaisePropertyChanged(NameOf(HasCover))
                RaisePropertyChanged(NameOf(IsCoverBackdropVisible))
                Return
            End If
            Dim request = Interlocked.Increment(_coverRequest)
            Dim path = track.FilePath
            ' MPRIS braucht das Bild als Datei. Ohne MPRIS spart man sich das Auslagern.
            Dim exportArt = _mpris IsNot Nothing

            Task.Run(Sub()
                         Dim bitmap As Bitmap
                         Dim artFile As String
                         If String.IsNullOrWhiteSpace(track.RemoteCoverUrl) Then
                             bitmap = CoverArtService.Load(path)
                             artFile = If(exportArt, CoverArtService.ExportArtFile(path), String.Empty)
                         Else
                             ' Fuer einen Stream gibt es keine Tondatei zum Auslagern: ExportArtFile
                             ' liefe ueber TagLib und Verzeichnispruefungen ins Leere. Das Bild kommt
                             ' ueber das Netz und wird beim Laden gleich mit abgelegt, sonst ginge
                             ' MPRIS ohne Bild hinaus.
                             Dim remote = CoverArtService.LoadRemote(track.RemoteCoverUrl, exportArt)
                             bitmap = remote.Cover
                             artFile = remote.ArtFile
                         End If
                         Dispatcher.UIThread.Post(
                             Sub()
                                 If Volatile.Read(_coverRequest) <> request Then Return
                                 _currentCover = bitmap
                                 RaisePropertyChanged(NameOf(CurrentCover))
                                 RaisePropertyChanged(NameOf(HasCover))
                                 RaisePropertyChanged(NameOf(IsCoverBackdropVisible))
                                 If exportArt Then SetMprisArt(track, artFile)
                             End Sub)
                     End Sub)
        End Sub

        ''' <summary>Liest Anzeige und Titelbild des laufenden Titels neu. Nach dem Taggen
        ''' stimmt beides nicht mehr: die Datei traegt jetzt andere Kennzeichen, ein anderes Bild
        ''' und womoeglich einen anderen Namen.</summary>
        Public Sub RefreshAfterTagging()
            RebuildRows()
            If _currentTrack Is Nothing Then Return
            RaiseCurrentTrackChanged()
            LoadCoverAsync(_currentTrack)
        End Sub

        Private Sub RaiseCurrentTrackChanged()
            RaisePropertyChanged(NameOf(CurrentTrack))
            RaisePropertyChanged(NameOf(CurrentTitle))
            RaisePropertyChanged(NameOf(CurrentArtist))
            RaisePropertyChanged(NameOf(CurrentAlbum))
            RaisePropertyChanged(NameOf(CurrentYearText))
            RaisePropertyChanged(NameOf(HasCurrentYear))
            RaisePropertyChanged(NameOf(CurrentDetail))
            RaisePropertyChanged(NameOf(HasCurrentTrack))
        End Sub

        Private Sub UpdatePlayingRow()
            For Each row In _rowsByTrack.Values
                row.IsPlaying = Object.ReferenceEquals(row.Track, _currentTrack)
            Next
        End Sub

        ' Die Liste fuellen

        ''' <summary>Nimmt Dateien und Ordner an, wie sie aus einem Dialog oder von einem
        ''' Ablegen kommen. Das Einlesen laeuft im Hintergrund; die Liste waechst dabei in
        ''' Haeppchen, damit man den ersten Titel schon starten kann, waehrend der Rest noch
        ''' kommt.</summary>
        ''' <param name="playFirst">Den ersten eingelesenen Titel sofort spielen, sobald das
        ''' erste Haeppchen da ist - nicht erst, wenn ein grosser Ordner ganz durch ist. Steht er
        ''' schon in der Liste, wird der vorhandene Eintrag gespielt.</param>
        Public Async Function AddPathsAsync(paths As IEnumerable(Of String), Optional playFirst As Boolean = False) As Task
            If paths Is Nothing Then Return
            Dim requested = paths.Where(Function(p) Not String.IsNullOrWhiteSpace(p)).ToList()
            If requested.Count = 0 Then Return

            ' Eine per Kommandozeile, Dateimanager oder Ablegen übergebene M3U ist eine Liste,
            ' keine Audiodatei. Sie ersetzt daher die lokale Liste und wird mit ihren relativen
            ' Pfaden am Ort der M3U aufgelöst.
            Dim playlists = requested.Where(AddressOf M3uPlaylistService.IsPlaylist).ToList()
            If playlists.Count > 0 Then
                Await LoadM3uAsync(playlists.Last())
                requested = requested.Where(Function(path) Not M3uPlaylistService.IsPlaylist(path)).ToList()
                If requested.Count = 0 Then Return
            End If
            Await ReadPathsAsync(requested, playFirst, replace:=False)
        End Function

        ''' <param name="replace">Die gelesenen Titel treten an die Stelle der bisherigen Liste, sofern
        ''' es welche gibt.</param>
        Private Async Function ReadPathsAsync(requested As List(Of String), playFirst As Boolean, replace As Boolean) As Task
            If _isScanning Then
                _queuedAdds.Enqueue((requested, playFirst, replace))
                StatusText = LocalizationService.T("Es wird noch eingelesen.")
                Return
            End If

            _isScanning = True
            StatusText = LocalizationService.T("Wird eingelesen.")
            Try
                Dim files = Await Task.Run(Function() CollectFiles(requested, _shutdown.Token))
                Dim added = 0
                If replace AndAlso files.Count > 0 AndAlso Not _shutdown.IsCancellationRequested Then ClearPlaylist()

                For Each portion In SplitIntoBatches(files, 200)
                    Dim batch = Await Task.Run(Function() ReadTracks(portion, _shutdown.Token))
                    If _shutdown.IsCancellationRequested Then Exit For
                    AppendTracks(batch)
                    added += batch.Count

                    Dim first = batch.FirstOrDefault()
                    If playFirst AndAlso first IsNot Nothing Then
                        playFirst = False
                        Play(_tracks.FirstOrDefault(Function(t) String.Equals(t.Identity, first.Identity, StringComparison.Ordinal)))
                    End If
                    StatusText = LocalizationService.Format("{0} Titel eingelesen.", added)
                Next

                StatusText = If(added = 0, LocalizationService.T("Keine abspielbaren Dateien gefunden."), String.Empty)
                SavePlaylist()
            Catch ex As Exception
                DiagnosticLogService.LogException("Playlist.Add", ex)
                StatusText = LocalizationService.T("Das Einlesen ist fehlgeschlagen.")
            Finally
                _isScanning = False
            End Try

            ' Was waehrenddessen kam, ist jetzt dran - eines nach dem anderen, in der Reihenfolge,
            ' in der es kam.
            If _queuedAdds.Count > 0 AndAlso Not _shutdown.IsCancellationRequested Then
                Dim queued = _queuedAdds.Dequeue()
                Await ReadPathsAsync(queued.Paths, queued.PlayFirst, queued.Replace)
            End If
        End Function

        ''' <summary>Liest die eingelegte Audio-CD ein. CDDA-Titel sind keine Dateien und werden
        ''' deshalb getrennt vom Dateiscanner behandelt. Sie leben nur in dieser Sitzung: nach
        ''' einem Neustart kann dasselbe Laufwerk eine andere CD enthalten.</summary>
        Public Async Function AddAudioCdAsync() As Task
            StatusText = LocalizationService.T("Audio-CD wird gelesen.")
            Try
                Dim disc = Await Task.Run(AddressOf AudioCdService.ReadFirstDiscInfo)
                If _shutdown.IsCancellationRequested Then Return
                If disc.Tracks.Count = 0 Then
                    StatusText = LocalizationService.T("Keine Audio-CD gefunden oder das Laufwerk ist nicht lesbar.")
                    Return
                End If
                SetAudioCdTracks(disc.Tracks, selectPlaylist:=True)
                StatusText = LocalizationService.Format("{0} Titel von Audio-CD verfügbar.", disc.Tracks.Count)
                ' Die CD selbst bringt keine Namen mit - die kommen aus der Erkennung.
                SetAudioCdToc(disc.Toc)
                IdentifyDisc(disc.Toc)
            Catch ex As Exception
                DiagnosticLogService.LogException("AudioCd.Add", ex)
                StatusText = LocalizationService.T("Die Audio-CD konnte nicht gelesen werden.")
            End Try
        End Function

        ''' <summary>Wirft die eingelegte CD aus und entfernt ihre temporaere Wiedergabeliste
        ''' sofort, statt auf den naechsten Durchlauf des Laufwerkmonitors zu warten.</summary>
        Public Async Function EjectAudioCdAsync() As Task
            Dim track = _audioCdTracks.FirstOrDefault()
            If track Is Nothing Then Return
            Dim devicePath As String = Nothing
            Dim number As Integer
            Dim lastTrack As Integer
            If Not Track.TryGetAudioCdSource(track.FilePath, devicePath, number, lastTrack) Then Return

            Dim ejected = Await Task.Run(Function() AudioCdService.Eject(devicePath))
            If Not ejected Then
                StatusText = LocalizationService.T("Die Audio-CD konnte nicht ausgeworfen werden.")
                Return
            End If
            StopPlayback()
            SetAudioCdTracks(New List(Of Track)(), selectPlaylist:=False)
            SetAudioCdToc(Nothing)
            IdentifyDisc(Nothing)
        End Function

        ''' <summary>Der Monitor fragt in kleinen Abstaenden die TOC ab. Nur ein Lauf darf zugleich
        ''' lesen; optische Laufwerke reagieren auf parallele TOC-Anfragen teilweise traege.</summary>
        Private Async Sub CheckAudioCd()
            If _shutdown.IsCancellationRequested OrElse Interlocked.Exchange(_audioCdCheckRunning, 1) <> 0 Then Return
            Try
                Dim disc = Await Task.Run(AddressOf AudioCdService.ReadFirstDiscInfo)
                Dispatcher.UIThread.Post(Sub()
                                             SetAudioCdTracks(disc.Tracks, selectPlaylist:=True)
                                             SetAudioCdToc(disc.Toc)
                                             IdentifyDisc(disc.Toc)
                                         End Sub)
            Catch ex As Exception
                DiagnosticLogService.LogException("AudioCd.Monitor", ex)
            Finally
                Interlocked.Exchange(_audioCdCheckRunning, 0)
            End Try
        End Sub

        Private Sub SetAudioCdTracks(tracks As List(Of Track), selectPlaylist As Boolean)
            If _shutdown.IsCancellationRequested Then Return
            tracks = If(tracks, New List(Of Track)())
            Dim hadAudioCd = _audioCdTracks.Count > 0
            Dim unchanged = tracks.Count = _audioCdTracks.Count AndAlso
                            tracks.Select(Function(track) track.FilePath).SequenceEqual(_audioCdTracks.Select(Function(track) track.FilePath), StringComparer.Ordinal)
            If unchanged Then Return

            For Each track In _audioCdTracks
                _rowsByTrack.Remove(track)
            Next
            _audioCdTracks.Clear()
            _audioCdTracks.AddRange(tracks)
            For Each track In _audioCdTracks
                _rowsByTrack(track) = New PlaylistTrackRow(track)
            Next
            RaisePropertyChanged(NameOf(HasAudioCd))
            RebuildAudioCdPlayOrder()

            ' Ohne Scheibe darf die Ansicht nicht auf einer nun leeren CD-Liste stehen bleiben.
            ' Der eigene Hinweis erreicht den Konverter, damit cdparanoia abgebrochen und dessen
            ' Decke anschliessend geschlossen wird.
            If _audioCdTracks.Count = 0 Then
                If _selectedPlaylist = PlaylistKind.AudioCd OrElse selectPlaylist Then SelectedPlaylist = PlaylistKind.Files
                If hadAudioCd Then RaiseEvent AudioCdRemoved(Me, EventArgs.Empty)
                Return
            End If

            If _selectedPlaylist = PlaylistKind.AudioCd OrElse selectPlaylist Then
                SelectedPlaylist = PlaylistKind.AudioCd
                ' SetField ruft bei bereits ausgewaehlter CD nicht neu auf.
                RebuildRows()
            End If
        End Sub

        ''' <summary>Sammelt die abspielbaren Dateien unter den angegebenen Pfaden. Ordner werden
        ''' durchgegangen, Dateien direkt genommen. Sortiert wird je Ordner nach Dateiname, weil
        ''' das Betriebssystem keine Reihenfolge zusichert und ein Album sonst gemischt ankaeme.</summary>
        Private Shared Function CollectFiles(paths As List(Of String), cancellation As CancellationToken) As List(Of String)
            Dim files As New List(Of String)()

            For Each path In paths
                If cancellation.IsCancellationRequested Then Exit For
                Try
                    If Directory.Exists(path) Then
                        CollectFolder(path, files, cancellation)
                    ElseIf File.Exists(path) AndAlso TagReadService.IsSupportedFile(path) Then
                        files.Add(path)
                    ElseIf File.Exists(path) AndAlso CueSheetService.IsCueFile(path) Then
                        ' Eine CUE steht fuer die Albumdatei, die sie beschreibt. Zerlegt wird
                        ' beim Einlesen, das findet die CUE neben der Datei von selbst wieder.
                        Dim audio = CueSheetService.ResolveAudioFile(path)
                        If audio IsNot Nothing AndAlso Not files.Contains(audio, StringComparer.Ordinal) Then files.Add(audio)
                    End If
                Catch ex As Exception
                    DiagnosticLogService.LogException("Playlist.Collect", ex)
                End Try
            Next

            Return files
        End Function

        Private Shared Sub CollectFolder(folder As String, files As List(Of String), cancellation As CancellationToken)
            If cancellation.IsCancellationRequested Then Return

            Dim own As New List(Of String)()
            Try
                For Each file In Directory.EnumerateFiles(folder)
                    If TagReadService.IsSupportedFile(file) Then own.Add(file)
                Next
            Catch ex As Exception
                ' Ein Ordner ohne Leserecht ist kein Grund, den ganzen Lauf abzubrechen.
                DiagnosticLogService.Log("Playlist.Collect", $"{folder}: {ex.Message}")
                Return
            End Try

            own.Sort(StringComparer.CurrentCultureIgnoreCase)
            files.AddRange(own)

            Try
                Dim subFolders = Directory.EnumerateDirectories(folder).ToList()
                subFolders.Sort(StringComparer.CurrentCultureIgnoreCase)
                For Each subFolder In subFolders
                    CollectFolder(subFolder, files, cancellation)
                Next
            Catch ex As Exception
                DiagnosticLogService.Log("Playlist.Collect", $"{folder}: {ex.Message}")
            End Try
        End Sub

        Private Shared Function ReadTracks(paths As List(Of String), cancellation As CancellationToken) As List(Of Track)
            Dim tracks As New List(Of Track)()
            For Each path In paths
                If cancellation.IsCancellationRequested Then Exit For
                ' Eine Albumdatei mit CUE-Sheet kommt als ihre einzelnen Titel an.
                tracks.AddRange(TagReadService.ReadWithCue(path))
            Next
            Return tracks
        End Function

        ''' <summary>Zerlegt die Liste in Haeppchen. Heisst NICHT "Chunk": so hiesse auch die
        ''' Erweiterungsmethode von LINQ, und der Aufruf traefe dann die falsche.</summary>
        Private Shared Iterator Function SplitIntoBatches(Of T)(items As List(Of T), size As Integer) As IEnumerable(Of List(Of T))
            Dim index = 0
            Do While index < items.Count
                Yield items.GetRange(index, Math.Min(size, items.Count - index))
                index += size
            Loop
        End Function

        Private Sub AppendTracks(tracks As IEnumerable(Of Track))
            Dim known As New Dictionary(Of String, Track)(StringComparer.Ordinal)
            For Each entry In _tracks
                known.TryAdd(entry.Identity, entry)
            Next
            Dim changed = False
            ' Wohin die Titel eines CUE-Sheets kommen, wenn ihre Datei schon als GANZES in der Liste
            ' stand - etwa aus der Zeit, bevor FerrumKix CUE-Sheets las. Sie treten an deren Stelle,
            ' statt den alten Eintrag stehen zu lassen und sich hinten anzuhaengen.
            Dim insertAt As New Dictionary(Of String, Integer)(StringComparer.Ordinal)

            For Each track In tracks
                ' Denselben Pfad zweimal in der Liste zu haben ist fast immer ein Versehen; wer ihn
                ' wirklich zweimal will, kann ihn zweimal abspielen. Eingelesen wurde er trotzdem
                ' gerade, die Datei ist also da - galt sie als fehlend, gilt sie es jetzt nicht mehr.
                Dim existing As Track = Nothing
                If known.TryGetValue(track.Identity, existing) Then
                    SetMissing(existing, False)
                    Continue For
                End If
                Dim whole As Track = Nothing
                ' Der laufende Titel bleibt stehen: ihn herauszunehmen risse die Wiedergabe ab.
                If track.IsCueTrack AndAlso known.TryGetValue(track.FilePath, whole) AndAlso
                   Not whole.IsCueTrack AndAlso Not Object.ReferenceEquals(whole, _currentTrack) Then
                    insertAt(track.FilePath) = _tracks.IndexOf(whole)
                    _tracks.Remove(whole)
                    _rowsByTrack.Remove(whole)
                    known.Remove(whole.Identity)
                End If
                known.Add(track.Identity, track)
                Dim position As Integer
                If insertAt.TryGetValue(track.FilePath, position) Then
                    _tracks.Insert(position, track)
                    insertAt(track.FilePath) = position + 1
                Else
                    _tracks.Add(track)
                End If
                _rowsByTrack(track) = New PlaylistTrackRow(track)
                changed = True
            Next

            If Not changed Then Return
            RebuildPlayOrder()
            RebuildRows()
        End Sub

        Public Sub ClearPlaylist()
            StopPlayback()
            _tracks.Clear()
            _rowsByTrack.Clear()
            _collapsedFolders.Clear()
            _playOrder.Clear()
            _currentTrack = Nothing
            _currentCover = Nothing
            RaiseCurrentTrackChanged()
            RaisePropertyChanged(NameOf(CurrentCover))
            RaisePropertyChanged(NameOf(HasCover))
            RebuildRows()
            SavePlaylist()
        End Sub

        Public Sub RemoveTracks(tracks As IEnumerable(Of Track))
            If tracks Is Nothing Then Return
            Dim doomed = New HashSet(Of Track)(tracks)
            If doomed.Count = 0 Then Return

            _tracks.RemoveAll(Function(t) doomed.Contains(t))
            For Each track In doomed
                _rowsByTrack.Remove(track)
            Next

            If _currentTrack IsNot Nothing AndAlso doomed.Contains(_currentTrack) Then
                StopPlayback()
                _currentTrack = Nothing
                RaiseCurrentTrackChanged()
            End If

            RebuildPlayOrder()
            RebuildRows()
            SavePlaylist()
        End Sub

        ''' <summary>Verschiebt einen Titel vor einen anderen. Die gespeicherte Grundreihenfolge
        ''' wird nur ausserhalb des Zufallsmodus bearbeitet; dort zeigt die Liste ohnehin die
        ''' voruebergehende Abspielreihenfolge.</summary>
        Public Sub MoveTrackBefore(source As Track, target As Track)
            If _isShuffle OrElse source Is Nothing OrElse target Is Nothing OrElse Object.ReferenceEquals(source, target) Then Return
            Dim sourceIndex = _tracks.IndexOf(source)
            Dim targetIndex = _tracks.IndexOf(target)
            If sourceIndex < 0 OrElse targetIndex < 0 Then Return
            _tracks.RemoveAt(sourceIndex)
            If sourceIndex < targetIndex Then targetIndex -= 1
            _tracks.Insert(targetIndex, source)
            RebuildPlayOrder()
            RebuildRows()
            SavePlaylist()
        End Sub

        Public Function TracksInGroup(group As PlaylistGroupRow) As List(Of Track)
            If group Is Nothing Then Return New List(Of Track)()
            Return ActiveTracks().Where(Function(track) String.Equals(track.FolderPath, group.FolderPath, StringComparison.Ordinal)).ToList()
        End Function

        Public Sub PlayGroup(group As PlaylistGroupRow)
            Dim first = TracksInGroup(group).FirstOrDefault(Function(track) IsPlayable(track))
            If first IsNot Nothing Then Play(first)
        End Sub

        ' Fehlende Dateien

        ''' <summary>Mindestens ein Titel der Liste hat keine Datei mehr. Blendet den Knopf ein, der
        ''' sie alle auf einmal entfernt.</summary>
        Public ReadOnly Property HasMissingTracks As Boolean
            Get
                Return _rowsByTrack.Values.Any(Function(r) r.IsMissing)
            End Get
        End Property

        Private Sub SetMissing(track As Track, value As Boolean)
            Dim row As PlaylistTrackRow = Nothing
            If Not _rowsByTrack.TryGetValue(track, row) OrElse row.IsMissing = value Then Return
            row.IsMissing = value
            RaisePropertyChanged(NameOf(HasMissingTracks))
        End Sub

        ''' <summary>Prueft erneut, sobald das Fenster wieder in den Vordergrund kommt - ein
        ''' eingestecktes Laufwerk soll seine Titel zurueckbekommen, ohne dass man etwas tun muss.
        ''' Hoechstens alle 15 Sekunden.</summary>
        Public Sub RecheckMissingFiles()
            If Date.UtcNow - _lastMissingCheckUtc < MissingCheckInterval Then Return
            CheckMissingFiles(reportCount:=False)
        End Sub

        ''' <summary>Stellt fest, welche Titel keine Datei mehr haben, und markiert sie. Die
        ''' Pruefung laeuft im Hintergrund: bei tausend Titeln auf einem Netzlaufwerk dauert sie,
        ''' und die Liste soll so lange schon bedienbar sein.</summary>
        ''' <param name="reportCount">Die Anzahl in der Fussleiste melden. Beim Start ja, beim
        ''' stillen Nachpruefen nicht.</param>
        Private Async Sub CheckMissingFiles(reportCount As Boolean)
            If _missingCheckRunning OrElse _tracks.Count = 0 Then Return
            _missingCheckRunning = True
            _lastMissingCheckUtc = Date.UtcNow
            Try
                Dim snapshot = _tracks.ToList()
                Dim cancellation = _shutdown.Token
                Dim missing = Await Task.Run(Function() FindMissing(snapshot, cancellation))
                If cancellation.IsCancellationRequested Then Return

                ' Was inzwischen aus der Liste genommen wurde, hat keine Zeile mehr und bleibt aussen vor.
                For Each track In snapshot
                    Dim row As PlaylistTrackRow = Nothing
                    If _rowsByTrack.TryGetValue(track, row) Then row.IsMissing = missing.Contains(track)
                Next
                RaisePropertyChanged(NameOf(HasMissingTracks))

                If reportCount AndAlso missing.Count > 0 AndAlso String.IsNullOrEmpty(StatusText) Then
                    StatusText = LocalizationService.Format("{0} Titel nicht gefunden.", missing.Count)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Playlist.CheckMissing", ex)
            Finally
                _missingCheckRunning = False
            End Try
        End Sub

        Private Shared Function FindMissing(tracks As List(Of Track), cancellation As CancellationToken) As HashSet(Of Track)
            Dim missing As New HashSet(Of Track)()
            For Each track In tracks
                If cancellation.IsCancellationRequested Then Exit For
                Try
                    ' Ein optisches Laufwerk existiert auch bei ausgeworfenem Medium. Die
                    ' Verfuegbarkeit klaert mpv beim Start; eine CD deshalb nie als "Datei fehlt"
                    ' markieren, sonst bliebe sie nach dem Wiedereinlegen ausgegraut.
                    If track.IsAudioCdTrack Then Continue For
                    If Not File.Exists(track.FilePath) Then missing.Add(track)
                Catch ex As Exception
                    DiagnosticLogService.Log("Playlist.CheckMissing", $"{track.FilePath}: {ex.Message}")
                End Try
            Next
            Return missing
        End Function

        Private Sub RemoveMissingTracks()
            Dim missing = _tracks.Where(Function(t)
                                            Dim row As PlaylistTrackRow = Nothing
                                            Return _rowsByTrack.TryGetValue(t, row) AndAlso row.IsMissing
                                        End Function).ToList()
            If missing.Count = 0 Then Return
            RemoveTracks(missing)
            StatusText = LocalizationService.Format("{0} fehlende Titel entfernt.", missing.Count)
        End Sub

        Public Sub ToggleGroup(group As PlaylistGroupRow)
            If group Is Nothing Then Return
            If group.IsExpanded Then
                _collapsedFolders.Add(group.FolderPath)
            Else
                _collapsedFolders.Remove(group.FolderPath)
            End If
            RebuildRows()
        End Sub

        ''' <summary>Baut die angezeigten Zeilen neu auf: gefiltert, nach Ordner gruppiert,
        ''' zugeklappte Gruppen ohne ihre Titel.</summary>
        Private Sub RebuildRows()
            Rows.Clear()

            Dim filtered = ActiveTracks().Where(AddressOf MatchesSearch).ToList()

            ' Zufall ist nicht nur ein Abspielmodus: die sichtbare Liste zeigt dieselbe Reihenfolge.
            ' Albumüberschriften würden einen gemischten Durchlauf wieder künstlich zusammenziehen.
            If _selectedPlaylist = PlaylistKind.Files AndAlso _isShuffle Then
                Dim number = 1
                For Each track In _playOrder.Where(Function(entry) filtered.Contains(entry))
                    Dim row As PlaylistTrackRow = Nothing
                    If Not _rowsByTrack.TryGetValue(track, row) Then
                        row = New PlaylistTrackRow(track)
                        _rowsByTrack(track) = row
                    End If
                    row.Number = number
                    row.IsPlaying = Object.ReferenceEquals(track, _currentTrack)
                    Rows.Add(row)
                    number += 1
                Next
                RaisePropertyChanged(NameOf(PlaylistSummary))
                RaisePropertyChanged(NameOf(IsPlaylistEmpty))
                RaisePropertyChanged(NameOf(HasMissingTracks))
                Return
            End If

            Dim groups = New List(Of String)()
            Dim byFolder = New Dictionary(Of String, List(Of Track))(StringComparer.Ordinal)

            For Each track In filtered
                Dim folder = track.FolderPath
                Dim bucket As List(Of Track) = Nothing
                If Not byFolder.TryGetValue(folder, bucket) Then
                    bucket = New List(Of Track)()
                    byFolder(folder) = bucket
                    groups.Add(folder)
                End If
                bucket.Add(track)
            Next

            For Each folder In groups
                Dim bucket = byFolder(folder)
                Dim header As New PlaylistGroupRow(folder, DescribeGroup(folder, bucket),
                                                   bucket.Count, bucket.Sum(Function(t) t.DurationSeconds))
                header.IsExpanded = Not _collapsedFolders.Contains(folder)
                Rows.Add(header)

                If Not header.IsExpanded Then Continue For

                Dim number = 1
                For Each track In bucket
                    Dim row As PlaylistTrackRow = Nothing
                    If Not _rowsByTrack.TryGetValue(track, row) Then
                        row = New PlaylistTrackRow(track)
                        _rowsByTrack(track) = row
                    End If
                    row.Number = number
                    row.IsPlaying = Object.ReferenceEquals(track, _currentTrack)
                    Rows.Add(row)
                    number += 1
                Next
            Next

            RaisePropertyChanged(NameOf(PlaylistSummary))
            RaisePropertyChanged(NameOf(IsPlaylistEmpty))
            RaisePropertyChanged(NameOf(HasMissingTracks))
        End Sub

        ''' <summary>Die Ueberschrift einer Gruppe: "Interpret - Album [Jahr]". Fehlen die
        ''' Kennzeichen, steht der Ordnername da - der ist bei einer sortierten Sammlung meistens
        ''' genau diese Angabe.</summary>
        Private Shared Function DescribeGroup(folder As String, tracks As List(Of Track)) As String
            Dim first = tracks.FirstOrDefault()
            If first IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(first.Album) Then
                Dim artist = If(String.IsNullOrWhiteSpace(first.AlbumArtist), first.Artist, first.AlbumArtist)
                Dim text = If(String.IsNullOrWhiteSpace(artist), first.Album, $"{artist} - {first.Album}")
                If first.Year > 0 Then text &= $" [{first.Year}]"
                Return text
            End If

            Try
                Dim name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar))
                If Not String.IsNullOrEmpty(name) Then Return name
            Catch
            End Try
            Return folder
        End Function

        Private Function MatchesSearch(track As Track) As Boolean
            If String.IsNullOrEmpty(_searchText) Then Return True
            Dim needle = _searchText
            Return Contains(track.Title, needle) OrElse
                   Contains(track.Artist, needle) OrElse
                   Contains(track.Album, needle) OrElse
                   Contains(track.FilePath, needle)
        End Function

        Private Shared Function Contains(haystack As String, needle As String) As Boolean
            If String.IsNullOrEmpty(haystack) Then Return False
            Return haystack.IndexOf(needle, StringComparison.CurrentCultureIgnoreCase) >= 0
        End Function

        ''' <summary>Die Gesamtlaufzeit unter der Liste, immer mit Stunden: "00:32:21". Anders als
        ''' bei einem einzelnen Titel steht hier eine Summe, und die soll man vergleichen koennen.</summary>
        Private Shared Function FormatLongDuration(seconds As Double) As String
            If Double.IsNaN(seconds) OrElse Double.IsInfinity(seconds) OrElse seconds < 0 Then seconds = 0
            Dim span = TimeSpan.FromSeconds(Math.Floor(seconds))
            Return $"{CInt(Math.Floor(span.TotalHours)):00}:{span.Minutes:00}:{span.Seconds:00}"
        End Function

        ' Der Spieler

        Private Sub WirePlayer()
            AddHandler _player.TimeChanged, Sub(seconds) Dispatcher.UIThread.Post(Sub() OnTimeReported(seconds))
            AddHandler _player.FileLoaded,
                Sub(path) Dispatcher.UIThread.Post(
                    Sub()
                        ' Erst nach diesem Ereignis gehört eine Zeitmeldung sicher zum gerade
                        ' gewählten CD-Titel und nicht mehr zum vorherigen mpv-Input.
                        If _currentTrack IsNot Nothing AndAlso (_currentTrack.IsAudioCdTrack OrElse _currentTrack.IsCueTrack) AndAlso
                           String.Equals(_currentTrack.FilePath, path, StringComparison.Ordinal) Then
                            _audioCdTimeOffset = Nothing
                            _audioCdPlaybackLoaded = True
                        End If
                    End Sub)
            AddHandler _player.LoadFailed, Sub(filePath) Dispatcher.UIThread.Post(Sub() HandleUnplayableTrack(filePath, missing:=True))
            AddHandler _player.DurationChanged,
                Sub(seconds) Dispatcher.UIThread.Post(
                    Sub()
                        ' Die TOC liefert die exakte Dauer des einzelnen CD-Titels. mpv meldet
                        ' hier dagegen je nach Laufwerk die Dauer der kompletten Disc.
                        ' Ebenso beim CUE-Titel: mpv kennt nur die Dauer der ganzen Datei.
                        If _currentTrack Is Nothing OrElse Not (_currentTrack.IsAudioCdTrack OrElse _currentTrack.IsCueTrack) Then DurationSeconds = seconds
                    End Sub)
            AddHandler _player.PauseChanged, Sub(paused) Dispatcher.UIThread.Post(Sub() IsPlaying = Not paused)
            AddHandler _player.MuteChanged, Sub(muted) Dispatcher.UIThread.Post(Sub() SetField(_isMuted, muted, NameOf(IsMuted)))
            AddHandler _player.EndReached, AddressOf OnEndReached
            AddHandler _player.InitializationFailed,
                Sub(ex) Dispatcher.UIThread.Post(
                    Sub() StatusText = LocalizationService.T("libmpv lässt sich nicht laden. Ohne sie spielt FerrumKix nichts ab."))
            AddHandler _player.PlaybackTerminated,
                Sub() Dispatcher.UIThread.Post(
                    Sub()
                        IsPlaying = False
                        StatusText = LocalizationService.T("Die Wiedergabe wurde vom System beendet.")
                    End Sub)
        End Sub

        ''' <summary>Ein Titel ist zu Ende. NUR bei einem echten Dateiende geht es weiter: mpv
        ''' meldet dasselbe Ereignis auch, wenn WIR gestoppt oder einen anderen Titel geladen
        ''' haben, und dann waere ein Weiterschalten ein Titelsprung, den niemand ausgeloest
        ''' hat.</summary>
        Private Sub OnEndReached(reason As Integer, [error] As Integer)
            If reason = CInt(MpvInterop.MpvEndFileReason.Error) Then
                ' mpv konnte die Datei nicht oeffnen oder nicht zu Ende lesen. Welcher Titel es war,
                ' sagt das Ereignis nicht; gemeint ist der, der gerade dran ist. Fehlende Dateien
                ' kommen hier nicht an, die faengt AudioPlayer.LoadFailed vorher ab.
                Dispatcher.UIThread.Post(
                    Sub()
                        If _currentTrack IsNot Nothing Then HandleUnplayableTrack(_currentTrack.FilePath, missing:=False)
                    End Sub)
                Return
            End If
            If reason <> CInt(MpvInterop.MpvEndFileReason.Eof) Then Return
            Dispatcher.UIThread.Post(Sub() PlayNext(userRequested:=False))
        End Sub

        ''' <summary>mpv meldet die Stelle. Ein Titel, der wirklich laeuft, hat eine Datei - auch
        ''' wenn er vorhin als fehlend galt -, und die Zaehlung der Fehlschlaege beginnt neu.</summary>
        Private Sub OnTimeReported(seconds As Double)
            If _currentTrack IsNot Nothing AndAlso _currentTrack.IsAudioCdTrack Then
                If Not _audioCdPlaybackLoaded Then Return
                Dim titleDuration = Math.Max(0, _currentTrack.DurationSeconds)
                If Not _audioCdTimeOffset.HasValue Then
                    _audioCdTimeOffset = If(titleDuration > 0 AndAlso seconds > titleDuration, seconds, 0)
                End If
                ' Manche Laufwerke melden zuerst 0 (relativ) und wechseln erst beim Anlaufen auf
                ' die absolute Disc-Zeit. Den Wechsel nicht auf das Ende des Titels klemmen,
                ' sondern genau dort den Bezugspunkt setzen.
                If titleDuration > 0 AndAlso _audioCdTimeOffset.Value = 0 AndAlso seconds > titleDuration Then
                    _audioCdTimeOffset = seconds
                End If
                seconds -= _audioCdTimeOffset.Value
                If titleDuration > 0 Then seconds = Math.Clamp(seconds, 0, titleDuration)
            ElseIf _currentTrack IsNot Nothing AndAlso _currentTrack.IsCueTrack Then
                ' Bis mpv den neuen Bereich geladen hat, gehoert eine Meldung noch zum vorigen
                ' Titel - und laege, auf diesen umgerechnet, irgendwo.
                If Not _audioCdPlaybackLoaded Then Return
                Dim titleDuration = Math.Max(0, _currentTrack.DurationSeconds)
                seconds -= _currentTrack.StartSeconds
                seconds = If(titleDuration > 0, Math.Clamp(seconds, 0, titleDuration), Math.Max(0, seconds))
            End If
            PositionSeconds = seconds
            If seconds <= 0 Then Return
            _consecutiveFailures = 0
            If _currentTrack IsNot Nothing Then SetMissing(_currentTrack, False)
        End Sub

        ' Merken und wiederherstellen

        Private Sub LoadSettings()
            Dim settings = AppSettingsService.Current
            _volume = Math.Clamp(settings.Volume, 0, 100)
            _isMuted = settings.Muted
            _isShuffle = settings.Shuffle
            _repeat = CType(Math.Clamp(settings.RepeatMode, 0, 2), RepeatMode)
            _sidePanelWidth = Math.Clamp(settings.SidePanelWidth, 220, 520)

            _player.SetVolume(_volume)
            _player.SetMuted(_isMuted)
            _player.SetGapless(settings.GaplessPlayback)
            ApplyReplayGain()
        End Sub

        ''' <param name="allowResume">False, wenn beim Aufruf Dateien uebergeben wurden: dann
        ''' wird der zuletzt gespielte Titel nur ausgewaehlt, auch wenn das Fortsetzen an ist.</param>
        Private Sub RestorePlaylist(allowResume As Boolean)
            Dim stored = PlaylistStore.Load()
            If stored.Count = 0 Then Return

            For Each track In stored
                If String.IsNullOrWhiteSpace(track.FilePath) Then Continue For
                _tracks.Add(track)
                _rowsByTrack(track) = New PlaylistTrackRow(track)
            Next

            RebuildPlayOrder()
            RebuildRows()

            ' Der zuletzt gespielte Titel wird ausgewaehlt, aber NICHT gestartet - es sei denn, der
            ' Anwender hat das Fortsetzen ausdruecklich eingeschaltet. Eine Anwendung, die beim
            ' Oeffnen ungefragt Musik macht, ist eine Zumutung.
            Dim settings = AppSettingsService.Current
            Dim lastPath = settings.LastTrackPath
            If String.IsNullOrWhiteSpace(lastPath) Then Return
            Dim last = _tracks.FirstOrDefault(Function(t) String.Equals(t.Identity, lastPath, StringComparison.Ordinal))
            If last Is Nothing Then Return

            _currentTrack = last
            RaiseCurrentTrackChanged()
            UpdatePlayingRow()
            DurationSeconds = last.DurationSeconds
            LoadCoverAsync(last)
            FocusTrackInPlaylist(last)

            If Not allowResume OrElse Not settings.ResumeOnStart Then Return

            ' FORTSETZEN. Geladen wird sofort, gesprungen erst danach - beides geht ueber dieselbe
            ' Warteschlange und laeuft deshalb in dieser Reihenfolge ab. Ein Sprung vor dem Laden
            ' liefe ins Leere, weil mpv dann noch nichts offen hat.
            _audioCdPlaybackLoaded = Not last.IsCueTrack
            LoadIntoPlayer(last)
            _player.Play()
            _isStopped = False
            IsPlaying = True
            Dim resumeAt = Math.Clamp(settings.LastPositionSeconds, 0, Math.Max(0, last.DurationSeconds - 1))
            If resumeAt > 0 Then
                _player.Seek(resumeAt + last.StartSeconds)
                PositionSeconds = resumeAt
            End If
        End Sub

        Public Sub SavePlaylist()
            PlaylistStore.Save(_tracks.Where(Function(track) Not track.IsAudioCdTrack))
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            DisconnectFromSession()
            _shutdown.Cancel()
            _audioCdMonitor?.Dispose()
            RememberLocalPosition()
            SavePlaylist()
            AppSettingsService.Save()
            _player.Dispose()
            _shutdown.Dispose()
        End Sub

    End Class

End Namespace
