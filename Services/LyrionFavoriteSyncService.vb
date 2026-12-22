Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Net.Http
Imports System.Threading
Imports System.Threading.Tasks

Namespace Services

    ''' <summary>Gleicht die als Favorit gemerkten Alben des Lyrion Media Server in einen oertlichen
    ''' Ordner ab.
    '''
    ''' <para>Dieselbe Aufgabe wie das Skript lyrion-sync, nur ohne rsync und ohne die Bibliothek
    ''' einzuhaengen: die Dateien kommen ueber <c>/music/{id}/download</c> vom Server und sind
    ''' bitgenau dieselben. Einzustellen ist deshalb NUR der Zielordner.</para>
    '''
    ''' <para>Uebertragen wird ausschliesslich, was fehlt oder sich geaendert hat. Verglichen wird
    ''' ueber Groesse UND Aenderungszeit; beides liefert der Server zu jedem Titel mit. Die geholte
    ''' Datei bekommt die Aenderungszeit des Servers aufgepraegt - nur deshalb erkennt der naechste
    ''' Lauf sie wieder. Ein neu getaggter Titel wird damit nachgeholt, obwohl er gleich gross
    ''' geblieben ist; genau das uebersieht ein Abgleich, der allein auf die Groesse schaut.</para>
    '''
    ''' <para>Entfernt wird NUR, was ein frueherer Abgleich selbst in diesen Ordner geschrieben hat
    ''' (<see cref="LyrionSyncManifest"/>), was seitdem niemand veraendert hat und was nicht mehr zu
    ''' den Favoriten gehoert - und auch das erst nach einer Rueckfrage. Leer gewordene Ordner
    ''' verschwinden mit. Alles andere im Zielordner bleibt liegen, und Verknuepfungen darin wird nie
    ''' gefolgt.</para>
    '''
    ''' <para>DER LAUF GEHOERT DER ANWENDUNG, nicht der Ansicht: siehe
    ''' <see cref="Toggle"/>.</para></summary>
    Public NotInheritable Class LyrionFavoriteSyncService

        Private Sub New()
        End Sub

        Private Const PartialSuffix As String = ".part"

        ' Eigener Client: der Abgleich laedt grosse Dateien und darf nicht am kurzen Zeitlimit der
        ' Bibliotheksabfragen haengen.
        Private Shared ReadOnly Client As New HttpClient With {.Timeout = TimeSpan.FromMinutes(30)}

        ''' <summary>Ein Titel, wie ihn der Abgleich braucht.</summary>
        Public NotInheritable Class SyncTrack
            Public Property Id As String = String.Empty
            ''' <summary>Der Pfad UNTERHALB des Zielordners, aus der Serveradresse gewonnen.</summary>
            Public Property RelativePath As String = String.Empty
            Public Property Size As Long
            ''' <summary>Aenderungszeit des Servers als Unix-Sekunden.</summary>
            Public Property ModifiedUnix As Long
            ''' <summary>Was am Platz des Titels liegt, darf ersetzt werden: es stammt vom Abgleich,
            ''' oder die Rueckfrage wurde bestaetigt.</summary>
            Friend Property MayReplace As Boolean
        End Class

        ''' <summary>Was ein Lauf vorhat, ermittelt bevor er etwas anfasst.</summary>
        Public NotInheritable Class SyncPlan
            Public Property TargetRoot As String = String.Empty
            ''' <summary>Was geholt werden muss, weil es fehlt oder sich geaendert hat.</summary>
            Public Property Fetch As New List(Of SyncTrack)()
            ''' <summary>Titel, an deren Platz schon eine andere Datei liegt, die nicht vom Abgleich
            ''' stammt oder seitdem geaendert wurde. Ersetzt wird sie nur nach Rueckfrage.</summary>
            Public Property Replace As New List(Of SyncTrack)()
            ''' <summary>Dateien aus frueheren Abgleichen, die nicht mehr dazugehoeren, als Pfade
            ''' unterhalb des Zielordners.</summary>
            Public Property Remove As New List(Of String)()
            ''' <summary>Der Teil von <see cref="Remove"/>, den auch der Server nicht mehr unter diesem
            ''' Pfad fuehrt. Solche Titel koennen umgezogen sein.</summary>
            Friend Property Vanished As New HashSet(Of String)(StringComparer.Ordinal)
            ''' <summary>Dateien, die schon vor dem ersten Abgleich hier lagen und nicht mehr
            ''' dazugehoeren. Sie werden genannt, aber nie geloescht.</summary>
            Public Property Adopted As New List(Of String)()
            ''' <summary>Dateien im Zielordner, die nicht vom Abgleich stammen. Sie bleiben liegen.</summary>
            Public Property Foreign As New List(Of String)()
            ''' <summary>Titel, deren Platz hinter einer Verknuepfung liegt. Sie werden ausgelassen.</summary>
            Public Property Linked As Integer
            Friend Property Manifest As LyrionSyncManifest
            ''' <summary>Titel, die schon richtig im Zielordner liegen.</summary>
            Public Property UpToDate As Integer
            ''' <summary>Einer davon. An ihm zeigt sich, ob der Server ueberhaupt Dateien liefert.</summary>
            Friend Property KnownTrackId As String = String.Empty
            Public Property FavoriteAlbums As Integer
            ''' <summary>Favoriteneintraege ohne passendes Album - meist umbenannt oder neu
            ''' getaggt. MIT Adresse, nicht nur mit Namen: ueber die Adresse fuehrt der Server sie,
            ''' und nur mit ihr lassen sie sich wieder aus den Favoriten nehmen.</summary>
            Public Property Unresolved As New List(Of LyrionMediaServerService.FavoriteEntry)()

            Public ReadOnly Property BytesToFetch As Long
                Get
                    Return Fetch.Sum(Function(track) track.Size)
                End Get
            End Property

            Public ReadOnly Property HasWork As Boolean
                Get
                    Return Fetch.Count > 0 OrElse Remove.Count > 0
                End Get
            End Property
        End Class

        Public NotInheritable Class SyncResult
            Public Property Fetched As Integer
            Public Property Removed As Integer
            Public Property Failed As Integer
            ''' <summary>Ueberzaehlige Dateien, die wegen eines gescheiterten Titels liegen blieben.</summary>
            Public Property Kept As Integer
            Public Property BytesFetched As Long
            ''' <summary>Der Lauf wurde abgebrochen und hat nur einen Teil geschafft. Die Zahlen
            ''' oben gelten trotzdem: sie sagen, was schon im Zielordner liegt.</summary>
            Public Property Cancelled As Boolean
        End Class

        ''' <summary>Eine Rueckfrage, fertig uebersetzt. Gestellt wird sie von der Ansicht: der Dienst
        ''' kennt keine Oberflaeche.</summary>
        Public NotInheritable Class Question
            Public Property Title As String = String.Empty
            Public Property Message As String = String.Empty
            Public Property Details As String = String.Empty
            Public Property ConfirmText As String = String.Empty
        End Class

#Region "Der eine Lauf der Anwendung"

        ' Der Abgleich gehoert der ANWENDUNG und nicht der Lyrion-Ansicht: die wird bei jedem
        ' Oeffnen neu gebaut (PlayerView.ShowLyrionPanel). Haengt der Zustand am Panel, ist ein
        ' laufender Abgleich nach einem Blick auf die Wiedergabeliste unsichtbar - und der
        ' naechste Klick startet einen ZWEITEN Lauf auf denselben Ordner. Zwei Laeufe holen
        ' dieselbe Datei in dieselbe ".part"-Datei und loeschen nach dem Plan, den jeder fuer
        ' sich gefasst hat.
        '
        ' Gehalten wird er in LyrionTaskState, gemeinsam mit dem Durchsuchen der Serverbibliothek:
        ' auch die beiden duerfen nicht nebeneinander laufen, denn waehrend der Server liest, sind
        ' Alben- und Titelliste in Bewegung.
        Private Shared ReadOnly UnresolvedGate As New Object()
        ''' <summary>Die Favoriteneintraege ohne passendes Album aus dem LETZTEN Lauf. Sie werden
        ''' zu Beginn jedes Laufs geleert: eine Liste von vorgestern verleitete sonst dazu,
        ''' Eintraege zu loeschen, die es inzwischen wieder gibt.</summary>
        Private Shared _unresolved As New List(Of LyrionMediaServerService.FavoriteEntry)()
        ''' <summary>Der Server, zu dem sie gehoeren. Bis zum Aufraeumen kann laengst ein anderer
        ''' gewaehlt sein.</summary>
        Private Shared _unresolvedServer As LyrionServerProfile
        ''' <summary>Der komplette Favoritenbestand wurde veraendert. Die Ansicht haelt eine
        ''' eigene, bereits geladene Favoritenmenge und muss sie danach neu vom Server holen.</summary>
        Public Shared Event AllFavoritesCleared As EventHandler

        ''' <summary>Was der letzte Lauf an Favoriten NICHT aufloesen konnte. Daraus baut die
        ''' Ansicht ihre Nachfrage, ob diese Eintraege aus den Favoriten sollen.</summary>
        Public Shared ReadOnly Property Unresolved As IReadOnlyList(Of LyrionMediaServerService.FavoriteEntry)
            Get
                SyncLock UnresolvedGate
                    Return _unresolved.ToArray()
                End SyncLock
            End Get
        End Property

        ''' <summary>Startet den Abgleich, oder bricht den laufenden ab. EIN Knopf, EIN Lauf.</summary>
        ''' <param name="ask">Stellt die Rueckfragen vor dem Entfernen und Ersetzen. Wird von einem
        ''' Hintergrundfaden aus gerufen. True heisst ja, False behalten und weitermachen, Nothing den
        ''' ganzen Lauf abbrechen. Fehlt sie, gilt jede Frage als verneint.</param>
        Public Shared Sub Toggle(ask As Func(Of Question, Task(Of Boolean?)))
            ' Nur der eigene Vorgang wird abgebrochen: der Abgleichknopf soll kein Durchsuchen
            ' der Serverbibliothek beenden.
            If LyrionTaskState.RequestCancel(LyrionTaskState.Kind.Sync,
                                             LocalizationService.T("Abgleich wird abgebrochen …")) Then Return

            ' Erst fragen, OB ueberhaupt gestartet werden darf. Stuende die Pruefung auf den
            ' Zielordner davor, loeschte ein Klick bei fehlendem Ordner die Fortschrittszeile
            ' eines laufenden Durchsuchens - eine Ablehnung darf keinen fremden Vorgang
            ' uebermalen.
            Dim source = LyrionTaskState.TryBegin(LyrionTaskState.Kind.Sync)
            If source Is Nothing Then
                LyrionTaskState.SetStatus(LocalizationService.T("Es läuft gerade ein anderer Lyrion-Vorgang."))
                Return
            End If

            ' Der ganze Lauf bleibt bei dem Server und dem Ordner, die beim Klick galten.
            Dim server = AppSettingsService.ActiveLyrionServer.Snapshot()
            If String.IsNullOrWhiteSpace(server.SyncTargetPath) Then
                LyrionTaskState.SetStatus(LocalizationService.T("Bitte zuerst einen Zielordner für den Favoritenabgleich wählen."))
                LyrionTaskState.Finish()
                Return
            End If

            SetStatus(LocalizationService.T("Abgleich wird vorbereitet …"))
            ' Alles Weitere gehoert auf einen Hintergrundfaden: der Plan liest die Angaben zu
            ' tausenden Dateien und durchlaeuft den ganzen Zielordner, und die Antwort des Servers
            ' sind gut 20 MB JSON. Auf dem Oberflaechenfaden steht waehrenddessen das Fenster -
            ' und ein stehendes Fenster ist die unklarste Rueckmeldung von allen.
            Task.Run(Function() RunOnceAsync(server, ask, source.Token))
        End Sub

        ''' <summary>Nimmt die Favoriteneintraege, die der letzte Lauf keinem Album zuordnen
        ''' konnte, beim Server aus den Favoriten. Laeuft ueber DENSELBEN Zustand wie der Abgleich:
        ''' zwei Vorgaenge, die beide an der Favoritenliste des Servers arbeiten, duerfen nicht
        ''' nebeneinander laufen.
        '''
        ''' <para>Gefragt wird NICHT hier - der Dienst kennt keine Oberflaeche. Die Ansicht fragt
        ''' und ruft erst danach.</para></summary>
        Public Shared Sub StartUnresolvedCleanup()
            Dim entries As List(Of LyrionMediaServerService.FavoriteEntry)
            Dim server As LyrionServerProfile
            SyncLock UnresolvedGate
                entries = _unresolved.ToList()
                server = _unresolvedServer
            End SyncLock
            If entries.Count = 0 OrElse server Is Nothing Then Return

            Dim source = LyrionTaskState.TryBegin(LyrionTaskState.Kind.Cleanup)
            If source Is Nothing Then
                LyrionTaskState.SetStatus(LocalizationService.T("Es läuft gerade ein anderer Lyrion-Vorgang."))
                Return
            End If

            SetStatus(LocalizationService.Format("{0} Favoriten werden entfernt …", entries.Count))
            Task.Run(Function() CleanUpOnceAsync(entries, server, source.Token))
        End Sub

        ''' <summary>Entfernt bewusst alle Album-Favoriten. Die Sicherheitsabfrage liegt in der
        ''' Ansicht; der Dienst bleibt auch hier ohne UI-Abhaengigkeit.</summary>
        ''' <param name="chosen">Der Server, fuer den die Sicherheitsabfrage bestaetigt wurde.</param>
        Public Shared Sub StartAllFavoritesCleanup(chosen As LyrionServerProfile)
            Dim server = chosen.Snapshot()
            Dim source = LyrionTaskState.TryBegin(LyrionTaskState.Kind.Cleanup)
            If source Is Nothing Then
                LyrionTaskState.SetStatus(LocalizationService.T("Es läuft gerade ein anderer Lyrion-Vorgang."))
                Return
            End If
            SetStatus(LocalizationService.T("Album-Favoriten werden geladen …"))
            Task.Run(Async Function()
                         Try
                             Dim entries = Await LyrionMediaServerService.GetFavoriteEntriesAsync(source.Token, bulk:=True, server:=server)
                             If entries.Count = 0 Then
                                 LyrionTaskState.SetStatus(LocalizationService.T("Keine Album-Favoriten vorhanden."))
                                 LyrionTaskState.Finish()
                             Else
                                 SetStatus(LocalizationService.Format("{0} Album-Favoriten werden entfernt …", entries.Count))
                                 Await CleanUpOnceAsync(entries, server, source.Token)
                             End If
                             RaiseEvent AllFavoritesCleared(Nothing, EventArgs.Empty)
                         Catch ex As Exception
                             DiagnosticLogService.LogException("Lyrion.Favorites.Clear", ex)
                             LyrionTaskState.SetStatus(LocalizationService.T("Favoriten konnten nicht gelöscht werden."))
                             LyrionTaskState.Finish()
                             RaiseEvent AllFavoritesCleared(Nothing, EventArgs.Empty)
                         End Try
                     End Function)
        End Sub

        Private Shared Async Function CleanUpOnceAsync(entries As List(Of LyrionMediaServerService.FavoriteEntry),
                                                       server As LyrionServerProfile,
                                                       token As CancellationToken) As Task
            Dim removed = 0
            Dim missing = 0
            Dim failed = 0
            Dim done As New HashSet(Of String)(StringComparer.Ordinal)
            Try
                For Each entry In entries
                    If token.IsCancellationRequested Then Exit For
                    Try
                        ' Einzeln und jedes Mal frisch nachgeschlagen: die Nummer eines Eintrags
                        ' ist seine STELLE in der Liste und verschiebt sich mit jedem Loeschen
                        ' davor. Siehe LyrionMediaServerService.DeleteFavoriteAsync.
                        If Await LyrionMediaServerService.DeleteFavoriteAsync(entry.Url, token, server) Then
                            removed += 1
                        Else
                            ' Schon weg - anderswo entfernt. Zaehlt trotzdem als erledigt.
                            missing += 1
                        End If
                        done.Add(entry.Url)
                    Catch ex As OperationCanceledException When token.IsCancellationRequested
                        Exit For
                    Catch ex As Exception
                        failed += 1
                        DiagnosticLogService.LogAlways("Lyrion.Sync", $"{entry.Name} [{entry.Url}]: {ex.Message}")
                    End Try
                Next

                Dim text = LocalizationService.Format("{0} Favoriten entfernt.", removed + missing)
                If failed > 0 Then text &= " " & LocalizationService.Format("{0} fehlgeschlagen, siehe Protokoll.", failed)
                SetStatus(text)
            Catch ex As Exception
                SetStatus(ex.Message)
                DiagnosticLogService.LogException("Lyrion.Sync", ex)
            Finally
                SyncLock UnresolvedGate
                    ' Nur die wirklich erledigten fallen aus der Liste. Was uebrig bleibt, steht
                    ' beim naechsten Versuch wieder da - und nicht als stillschweigend erledigt.
                    _unresolved = _unresolved.Where(Function(entry) Not done.Contains(entry.Url)).ToList()
                End SyncLock
                LyrionTaskState.Finish()
            End Try
        End Function

        Private Shared Sub SetStatus(text As String)
            LyrionTaskState.SetStatus(text)
        End Sub

        ''' <summary>Der ganze Lauf mit seinen Meldungen. Faengt ALLES: ein Fehlschlag darf hier
        ''' nicht als unbeachtete Ausnahme eines Hintergrundfadens enden, sondern gehoert in die
        ''' Statuszeile.</summary>
        Private Shared Async Function RunOnceAsync(server As LyrionServerProfile, ask As Func(Of Question, Task(Of Boolean?)),
                                                   token As CancellationToken) As Task
            SyncLock UnresolvedGate
                _unresolved.Clear()
            End SyncLock
            Try
                Dim plan = Await BuildPlanAsync(server, AddressOf SetStatus, token)
                SyncLock UnresolvedGate
                    _unresolved = plan.Unresolved.ToList()
                    _unresolvedServer = server
                End SyncLock

                If plan.Unresolved.Count > 0 Then
                    ' LogAlways und nicht Log: das Protokoll ist ab Werk aus, und eine Meldung, die
                    ' auf ein leeres Protokoll verweist, ist schlimmer als gar keine.
                    DiagnosticLogService.LogAlways("Lyrion.Sync",
                        $"{plan.Unresolved.Count} Favoriten ohne passendes Album: " &
                        String.Join(", ", plan.Unresolved.Select(Function(entry) $"{entry.Name} [{entry.Url}]")))
                End If

                If plan.Foreign.Count > 0 Then
                    DiagnosticLogService.LogAlways("Lyrion.Sync",
                        $"{plan.Foreign.Count} Dateien stammen nicht vom Abgleich und bleiben liegen: " &
                        ListPaths(plan.Foreign, ", "))
                End If
                TidyUp(plan)

                Dim keptExisting = 0
                If plan.Replace.Count > 0 Then
                    If Await AskAsync(ask, ReplaceQuestion(plan)) Then
                        For Each track In plan.Replace : track.MayReplace = True : Next
                        plan.Fetch.AddRange(plan.Replace)
                    Else
                        keptExisting = plan.Replace.Count
                    End If
                    plan.Replace.Clear()
                End If
                Dim keptObsolete = 0
                If plan.Remove.Count > 0 AndAlso Not Await AskAsync(ask, RemoveQuestion(plan)) Then
                    keptObsolete = plan.Remove.Count
                    plan.Remove.Clear()
                End If

                If Not plan.HasWork Then
                    SetStatus(WithNotes(LocalizationService.Format("Abgleich: nichts zu tun, {0} Titel sind aktuell.", plan.UpToDate), plan, Nothing, keptExisting, keptObsolete))
                    Return
                End If

                SetStatus(LocalizationService.Format("Abgleich: {0} Titel holen ({1}), {2} entfernen …",
                                                     plan.Fetch.Count, FormatBytes(plan.BytesToFetch), plan.Remove.Count))
                Dim result = Await RunAsync(plan, server, AddressOf SetStatus, token)

                Dim template = If(result.Cancelled,
                                  "Abgleich abgebrochen: {0} geholt ({1}), {2} entfernt.",
                                  "Abgleich fertig: {0} geholt ({1}), {2} entfernt.")
                SetStatus(WithNotes(LocalizationService.Format(template, result.Fetched, FormatBytes(result.BytesFetched), result.Removed), plan, result, keptExisting, keptObsolete))
            Catch ex As OperationCanceledException When token.IsCancellationRequested OrElse TypeOf ex Is SyncDeclinedException
                ' Abgebrochen, bevor der Plan stand oder bei einer Rueckfrage - geholt wurde dann noch nichts.
                SetStatus(LocalizationService.T("Abgleich abgebrochen."))
            Catch ex As OperationCanceledException
                ' KEIN Abbruch: HttpClient meldet sein eigenes Zeitlimit als abgebrochenen Vorgang.
                ' Ohne diese Unterscheidung stuende "Abgleich abgebrochen." da, obwohl niemand
                ' abgebrochen hat - die Meldung, ueber die man am laengsten raetselt.
                SetStatus(LocalizationService.T("Der Server hat nicht rechtzeitig geantwortet. Der Abgleich wurde nicht ausgeführt."))
                DiagnosticLogService.LogException("Lyrion.Sync", ex)
            Catch ex As Exception
                SetStatus(ex.Message)
                DiagnosticLogService.LogException("Lyrion.Sync", ex)
            Finally
                LyrionTaskState.Finish()
            End Try
        End Function

        ''' <summary>Haengt an eine Schlussmeldung an, was sonst unter den Tisch fiele: gescheiterte
        ''' Dateien und Favoriten ohne Album. Beides steht auch bei "nichts zu tun" da - sonst
        ''' meldet ein zweiter Lauf Ruhe, obwohl zwei Favoriten weiterhin niemand aufloest.</summary>
        Private Shared Function WithNotes(text As String, plan As SyncPlan, result As SyncResult,
                                          keptExisting As Integer, keptObsolete As Integer) As String
            If result IsNot Nothing AndAlso result.Failed > 0 Then
                text &= " " & LocalizationService.Format("{0} fehlgeschlagen, siehe Protokoll.", result.Failed)
                If result.Kept > 0 AndAlso result.Kept = plan.Remove.Count Then
                    text &= " " & LocalizationService.T("Deshalb wurde nichts entfernt.")
                Else
                    keptObsolete += result.Kept
                End If
            End If
            If keptObsolete > 0 Then text &= " " & LocalizationService.Format("{0} überzählige Dateien behalten.", keptObsolete)
            If keptExisting > 0 Then text &= " " & LocalizationService.Format("{0} vorhandene Dateien nicht ersetzt.", keptExisting)
            If plan.Linked > 0 Then text &= " " & LocalizationService.Format("{0} Titel hinter Verknüpfungen übersprungen.", plan.Linked)
            If plan.Adopted.Count > 0 Then text &= " " & AdoptedNote(plan)
            If plan.Foreign.Count > 0 Then text &= " " & LocalizationService.Format("{0} andere Dateien im Zielordner bleiben unberührt.", plan.Foreign.Count)
            If plan IsNot Nothing AndAlso plan.Unresolved.Count > 0 Then
                text &= " " & LocalizationService.Format("{0} Favoriten ohne passendes Album übersprungen.", plan.Unresolved.Count)
            End If
            Return text
        End Function

        ''' <summary>Eine Rueckfrage wurde mit Abbrechen beantwortet. Bis dahin ist nichts geholt und
        ''' nichts geloescht.</summary>
        Private NotInheritable Class SyncDeclinedException
            Inherits OperationCanceledException
        End Class

        Private Shared Async Function AskAsync(ask As Func(Of Question, Task(Of Boolean?)), question As Question) As Task(Of Boolean)
            If ask Is Nothing Then Return False
            Dim answer = Await ask(question)
            If Not answer.HasValue Then Throw New SyncDeclinedException()
            Return answer.Value
        End Function

        Private Shared Function AdoptedNote(plan As SyncPlan) As String
            Return LocalizationService.Format("{0} Dateien lagen schon vor dem ersten Abgleich hier. Sie gehören nicht mehr zu den Favoriten und bleiben liegen.", plan.Adopted.Count)
        End Function

        Private Shared Function RemoveQuestion(plan As SyncPlan) As Question
            Dim details = ListPaths(plan.Remove, Environment.NewLine)
            If plan.Adopted.Count > 0 Then
                details &= Environment.NewLine & Environment.NewLine & AdoptedNote(plan) &
                           Environment.NewLine & ListPaths(plan.Adopted, Environment.NewLine)
            End If
            Return New Question With {
                .Title = LocalizationService.T("Dateien aus dem Zielordner löschen?"),
                .Message = LocalizationService.Format("{0} Dateien aus früheren Abgleichen gehören nicht mehr zu den Favoriten. Sollen sie aus {1} gelöscht werden?", plan.Remove.Count, plan.TargetRoot),
                .Details = details,
                .ConfirmText = LocalizationService.T("Dateien löschen")}
        End Function

        Private Shared Function ReplaceQuestion(plan As SyncPlan) As Question
            Return New Question With {
                .Title = LocalizationService.T("Vorhandene Dateien ersetzen?"),
                .Message = LocalizationService.Format("{0} Dateien in {1} tragen den Namen eines Favoritentitels, stammen aber nicht vom Abgleich oder wurden seitdem geändert. Sollen sie durch die Fassung des Servers ersetzt werden?", plan.Replace.Count, plan.TargetRoot),
                .Details = ListPaths(plan.Replace.Select(Function(track) track.RelativePath).ToList(), Environment.NewLine),
                .ConfirmText = LocalizationService.T("Dateien ersetzen")}
        End Function

        ''' <summary>Die Pfade als Text, ab zweihundert abgeschnitten: mehr liest niemand, und die
        ''' Anzahl steht ohnehin daneben.</summary>
        Private Shared Function ListPaths(paths As List(Of String), separator As String) As String
            Dim text = String.Join(separator, paths.Take(200))
            Return If(paths.Count > 200, text & separator & "…", text)
        End Function

#End Region

        ''' <summary>Stellt fest, was zu tun ist. Fasst nichts an.</summary>
        Public Shared Async Function BuildPlanAsync(server As LyrionServerProfile, report As Action(Of String), cancellationToken As CancellationToken) As Task(Of SyncPlan)
            Dim plan As New SyncPlan With {.TargetRoot = NormalizeRoot(server.SyncTargetPath)}
            If plan.TargetRoot.Length = 0 Then
                Throw New InvalidOperationException(LocalizationService.T("Bitte zuerst einen Zielordner für den Favoritenabgleich wählen."))
            End If

            ' Waehrend der Server liest, sind Alben- und Titelliste in Bewegung.
            Await RequireNoScanAsync(server, cancellationToken)
            report(LocalizationService.T("Alben werden gelesen …"))
            Dim albums = Await LyrionMediaServerService.GetAlbumsAsync(String.Empty, LyrionMediaServerService.AlbumSort.ArtistYear, cancellationToken, bulk:=True, server:=server, requireComplete:=True)
            Dim albumByFavoriteUrl As New Dictionary(Of String, String)(StringComparer.Ordinal)
            For Each album In albums
                If album.FavoritesUrl.Length > 0 AndAlso album.Id.Length > 0 Then albumByFavoriteUrl(album.FavoritesUrl) = album.Id
            Next

            report(LocalizationService.T("Favoriten werden gelesen …"))
            Dim favorites = Await LyrionMediaServerService.GetFavoriteEntriesAsync(cancellationToken, bulk:=True, server:=server, requireComplete:=True)
            Dim wantedAlbums As New HashSet(Of String)(StringComparer.Ordinal)
            For Each entry In favorites
                Dim albumId As String = Nothing
                If albumByFavoriteUrl.TryGetValue(entry.Url, albumId) Then
                    wantedAlbums.Add(albumId)
                Else
                    ' Kommt vor, wenn ein Album seit dem Merken umbenannt oder neu getaggt wurde:
                    ' die Favoritenadresse traegt Titel und Interpret, und beides stimmt dann nicht
                    ' mehr. Der Lauf geht weiter und meldet es.
                    plan.Unresolved.Add(entry)
                End If
            Next
            plan.FavoriteAlbums = wantedAlbums.Count
            ' Ohne diese Sperre haette eine Stoerung beim Server - Favoritenliste vorruebergehend
            ' leer, Albenabfrage ohne Ergebnis - zur Folge, dass der Sollstand leer ist und der
            ' Lauf den ganzen Zielordner als ueberfluessig ansieht und loescht.
            If wantedAlbums.Count = 0 Then
                Throw New InvalidOperationException(LocalizationService.T("Der Server meldet kein einziges Favoritenalbum. Der Abgleich bricht ab, damit der Zielordner nicht geleert wird."))
            End If

            report(LocalizationService.T("Titel werden gelesen …"))
            Dim mediaDirs = Await LyrionMediaServerService.GetMediaDirsAsync(cancellationToken, server)
            Dim tracks = Await LyrionMediaServerService.GetAllLibraryTracksAsync(cancellationToken, server, requireComplete:=True)
            ' Noch einmal: der Durchlauf kann waehrend der Abfragen begonnen haben.
            Await RequireNoScanAsync(server, cancellationToken)
            cancellationToken.ThrowIfCancellationRequested()

            ' Fehlen Titel in der Antwort, sieht ihr Album aus, als gehoerte es nicht mehr dazu. Dann
            ' lieber gar kein Lauf als einer, der den Bestand fuer ueberfluessig haelt.
            If tracks.Count = 0 Then
                Throw New InvalidOperationException(LocalizationService.T("Der Server liefert keine Titel. Der Abgleich bricht ab, es wurde nichts geändert."))
            End If
            Dim covered = New HashSet(Of String)(tracks.Where(Function(track) track.Id.Length > 0 AndAlso track.Url.Length > 0).
                                                        Select(Function(track) track.AlbumId), StringComparer.Ordinal)
            Dim bare = albums.Where(Function(album) wantedAlbums.Contains(album.Id) AndAlso Not covered.Contains(album.Id)).ToList()
            If bare.Count > 0 Then
                DiagnosticLogService.LogAlways("Lyrion.Sync", "Favoritenalben ohne Titel: " &
                                               String.Join(", ", bare.Select(Function(album) $"{album.Artist} - {album.Title}")))
                Throw New InvalidOperationException(LocalizationService.Format("Zu {0} Favoritenalben liefert der Server keine Titel. Der Abgleich bricht ab, es wurde nichts geändert.", bare.Count))
            End If

            ' Der Sollstand: voller Zielpfad je Titel. Auf Linux wird zwischen Gross- und
            ' Kleinschreibung unterschieden, der Vergleich also Ordinal.
            Dim wanted As New Dictionary(Of String, SyncTrack)(StringComparer.Ordinal)
            Dim unwanted As New HashSet(Of String)(StringComparer.Ordinal)
            For Each track In tracks
                Dim relative = RelativePathOf(track.Url, mediaDirs)
                If relative.Length = 0 Then Continue For
                Dim full As String
                Try
                    full = Path.GetFullPath(Path.Combine(plan.TargetRoot, relative))
                Catch ex As Exception
                    DiagnosticLogService.LogAlways("Lyrion.Sync", $"{track.Url}: {ex.Message}")
                    Continue For
                End Try
                ' Ein ".." in der Serveradresse duerfte nie aus dem Zielordner herausfuehren.
                If IsInside(plan.TargetRoot, full) Then
                    ' Gefuehrt wird der bereinigte Pfad, damit er derselbe ist wie beim Durchsehen des Ordners.
                    relative = Path.GetRelativePath(plan.TargetRoot, full)
                    If Not wantedAlbums.Contains(track.AlbumId) Then
                        unwanted.Add(relative)
                        Continue For
                    End If
                    wanted(relative) = New SyncTrack With {.Id = track.Id, .RelativePath = relative,
                                                           .Size = track.Size, .ModifiedUnix = track.ModifiedUnix}
                End If
            Next

            report(LocalizationService.Format("Zielordner wird verglichen ({0} Titel) …", wanted.Count))
            CompareTarget(plan, wanted, cancellationToken)
            plan.Vanished.UnionWith(plan.Remove.Where(Function(entry) Not unwanted.Contains(entry)))
            Return plan
        End Function

        Private Shared Async Function RequireNoScanAsync(server As LyrionServerProfile, cancellationToken As CancellationToken) As Task
            Dim progress = Await LyrionMediaServerService.GetScanProgressAsync(cancellationToken, server)
            If progress.Running Then
                Throw New InvalidOperationException(LocalizationService.T("Der Server liest gerade seine Bibliothek ein. Der Abgleich bricht ab, es wurde nichts geändert. Bitte danach noch einmal starten."))
            End If
        End Function

        ''' <summary>Haelt den Sollstand gegen den Zielordner und gegen die Liste dessen, was der
        ''' Abgleich dort geschrieben hat. Liest nur.</summary>
        Private Shared Sub CompareTarget(plan As SyncPlan, wanted As Dictionary(Of String, SyncTrack), cancellationToken As CancellationToken)
            Dim manifest = LyrionSyncManifest.Load(plan.TargetRoot)
            plan.Manifest = manifest
            Dim links As New Dictionary(Of String, Boolean)(StringComparer.Ordinal)

            ' Unterscheidet der Datentraeger Gross- und Kleinschreibung nicht, meint ein Eintrag in
            ' anderer Schreibweise dieselbe Datei wie ein gewuenschter Titel. Ohne diesen Schritt
            ' loeschte der Lauf, was er gerade fuer richtig befunden hat.
            Dim wantedAnyCase = wanted.Keys.ToLookup(Function(relative) relative, StringComparer.OrdinalIgnoreCase)
            Dim identity As New FileIdentity()
            For Each relative In manifest.Files.Keys.Where(Function(entry) Not wanted.ContainsKey(entry)).ToList()
                Dim twin = wantedAnyCase(relative).FirstOrDefault(
                    Function(entry) identity.IsSameFile(Path.Combine(plan.TargetRoot, entry), Path.Combine(plan.TargetRoot, relative)))
                If twin Is Nothing Then Continue For
                Dim line = manifest.Files(relative)
                line.Path = twin
                manifest.Files(twin) = line
                manifest.Files.Remove(relative)
            Next

            For Each pair In wanted
                cancellationToken.ThrowIfCancellationRequested()
                If IsBehindLink(plan.TargetRoot, pair.Key, links) Then
                    plan.Linked += 1
                    Continue For
                End If
                Dim info As New FileInfo(Path.Combine(plan.TargetRoot, pair.Key))
                ' Zwei Sekunden Spielraum, weil FAT Zeiten nur so genau fuehrt.
                If info.Exists AndAlso info.Length = pair.Value.Size AndAlso Math.Abs(ToUnix(info.LastWriteTimeUtc) - pair.Value.ModifiedUnix) <= 2 Then
                    plan.UpToDate += 1
                    plan.KnownTrackId = pair.Value.Id
                    ' Der erste Lauf in diesem Ordner: woher die Datei stammt, ist nicht zu wissen.
                    If Not manifest.Existed Then manifest.Adopt(pair.Key, info)
                ElseIf Not info.Exists OrElse manifest.IsOurs(pair.Key, info) Then
                    pair.Value.MayReplace = info.Exists
                    plan.Fetch.Add(pair.Value)
                Else
                    plan.Replace.Add(pair.Value)
                End If
            Next

            For Each relative In manifest.Files.Keys.Where(Function(entry) Not wanted.ContainsKey(entry)).ToList()
                cancellationToken.ThrowIfCancellationRequested()
                Dim full = Path.GetFullPath(Path.Combine(plan.TargetRoot, relative))
                Dim reachable = IsInside(plan.TargetRoot, full) AndAlso Not IsBehindLink(plan.TargetRoot, relative, links)
                If reachable AndAlso manifest.IsOurs(relative, New FileInfo(full)) Then
                    plan.Remove.Add(relative)
                ElseIf reachable AndAlso manifest.IsAdopted(relative, New FileInfo(full)) Then
                    plan.Adopted.Add(relative)
                ElseIf Directory.Exists(plan.TargetRoot) Then
                    ' Weg, oder inzwischen von jemand anderem veraendert: nicht mehr unsere. Fehlt der
                    ' ganze Zielordner, ist er wohl nur nicht eingehaengt, und die Liste bleibt.
                    manifest.Files.Remove(relative)
                End If
            Next

            If Not Directory.Exists(plan.TargetRoot) Then Return
            Dim known As New HashSet(Of String)(wanted.Keys.Concat(manifest.Files.Keys), StringComparer.OrdinalIgnoreCase)
            known.UnionWith(manifest.Unfinished.Concat(wanted.Keys).Select(Function(relative) relative & PartialSuffix))
            ' Verknuepfungen bleiben aussen vor, ihr Inhalt ebenso; ein unlesbarer Unterordner darf den
            ' Lauf nicht kippen.
            Dim options As New EnumerationOptions With {.RecurseSubdirectories = True, .IgnoreInaccessible = True,
                                                        .AttributesToSkip = FileAttributes.ReparsePoint}
            For Each entry In Directory.EnumerateFiles(plan.TargetRoot, "*", options)
                cancellationToken.ThrowIfCancellationRequested()
                Dim relative = Path.GetRelativePath(plan.TargetRoot, entry)
                If Not known.Contains(relative) Then plan.Foreign.Add(relative)
            Next
        End Sub

        ''' <summary>Was vor dem eigentlichen Lauf zu erledigen ist, auch wenn es sonst nichts zu tun
        ''' gibt: die Liste schreiben und eigene Zwischendateien eines abgebrochenen Laufs
        ''' wegraeumen.</summary>
        Private Shared Sub TidyUp(plan As SyncPlan)
            Dim links As New Dictionary(Of String, Boolean)(StringComparer.Ordinal)
            Dim candidates = plan.Manifest.Unfinished.Concat(plan.Fetch.Concat(plan.Replace).Select(Function(track) track.RelativePath)).
                                                      Concat(plan.Manifest.Files.Keys).Distinct(StringComparer.Ordinal).ToList()
            For Each relative In candidates
                Dim leftover = Path.GetFullPath(Path.Combine(plan.TargetRoot, relative & PartialSuffix))
                If Not IsInside(plan.TargetRoot, leftover) OrElse Not File.Exists(leftover) Then Continue For
                If IsBehindLink(plan.TargetRoot, relative & PartialSuffix, links) Then Continue For
                DeleteAndPrune(plan.TargetRoot, leftover)
            Next
            If Directory.Exists(plan.TargetRoot) Then plan.Manifest.Unfinished.Clear()
            plan.Manifest.Save()
        End Sub

        ''' <summary>Fuehrt den Plan aus: erst holen, dann aufraeumen. In dieser Reihenfolge, damit
        ''' ein Abbruch mitten im Lauf nichts loescht, was noch nicht ersetzt wurde.
        '''
        ''' <para>Ein Abbruch WIRFT NICHT, sondern gibt zurueck, was bis dahin geschafft wurde:
        ''' "Abgleich abgebrochen." allein laesst offen, ob dabei schon etwas im Zielordner
        ''' gelandet ist.</para></summary>
        Public Shared Async Function RunAsync(plan As SyncPlan, server As LyrionServerProfile, report As Action(Of String), cancellationToken As CancellationToken) As Task(Of SyncResult)
            Dim result As New SyncResult()
            Directory.CreateDirectory(plan.TargetRoot)

            Dim done = 0
            Dim total = plan.BytesToFetch
            Dim bytesDone As Long = 0
            Dim failed As New List(Of SyncTrack)()
            Dim knownTrackId = plan.KnownTrackId
            For Each track In plan.Fetch
                If cancellationToken.IsCancellationRequested Then result.Cancelled = True : Return result
                done += 1
                ' Die Datenmenge steht mit in der Zeile: bei einem grossen Titel bleibt die
                ' Titelnummer sekundenlang stehen, und ohne einen zweiten Wert daneben ist nicht
                ' zu sehen, ob der Lauf noch arbeitet.
                report(LocalizationService.Format("Titel {0} von {1} · {2} von {3} · {4}",
                                                  done, plan.Fetch.Count, FormatBytes(bytesDone), FormatBytes(total),
                                                  Path.GetFileName(track.RelativePath)))
                Try
                    Await FetchAsync(plan, track, server, cancellationToken)
                    result.Fetched += 1
                    result.BytesFetched += track.Size
                    knownTrackId = track.Id
                Catch ex As OperationCanceledException When cancellationToken.IsCancellationRequested
                    result.Cancelled = True
                    Return result
                Catch ex As Exception
                    ' Ein einzelner Fehlschlag bricht den Lauf nicht ab; die Datei wird beim
                    ' naechsten Mal erneut versucht, weil sie weiterhin fehlt.
                    result.Failed += 1
                    failed.Add(track)
                    DiagnosticLogService.LogAlways("Lyrion.Sync", $"{track.RelativePath}: {ex.Message}")
                End Try
                bytesDone += track.Size
            Next

            Dim obsoletes = plan.Remove
            If obsoletes.Count > 0 AndAlso failed.Count > 0 Then
                ' Liefert der Server auch einen Titel nicht, der eben noch da war, ist er gestoert, und es
                ' wird gar nichts entfernt. Sonst bleibt nur, was zu einem gescheiterten Titel gehoeren
                ' kann: ist der auf dem Server umgezogen, waere sonst auch die alte Datei weg.
                Dim delivers = Await DeliversAsync(knownTrackId, server, cancellationToken)
                If cancellationToken.IsCancellationRequested Then result.Cancelled = True : Return result
                obsoletes = obsoletes.Where(Function(relative) delivers AndAlso Not (plan.Vanished.Contains(relative) AndAlso
                                                failed.Any(Function(track) MayBeSameTitle(track, plan.Manifest.Files(relative))))).ToList()
                result.Kept = plan.Remove.Count - obsoletes.Count
            End If
            If obsoletes.Count > 0 Then
                report(LocalizationService.Format("{0} überzählige Dateien werden entfernt …", obsoletes.Count))
                Dim links As New Dictionary(Of String, Boolean)(StringComparer.Ordinal)
                For Each relative In obsoletes
                    If cancellationToken.IsCancellationRequested Then result.Cancelled = True : Exit For
                    Dim obsolete = Path.GetFullPath(Path.Combine(plan.TargetRoot, relative))
                    ' Zwischen Plan und Loeschen koennen Minuten liegen - deshalb noch einmal.
                    If Not IsInside(plan.TargetRoot, obsolete) OrElse IsBehindLink(plan.TargetRoot, relative, links) OrElse
                       Not plan.Manifest.IsOurs(relative, New FileInfo(obsolete)) Then Continue For
                    If DeleteAndPrune(plan.TargetRoot, obsolete) Then
                        plan.Manifest.Files.Remove(relative)
                        result.Removed += 1
                    End If
                Next
                plan.Manifest.Save()
            End If
            Return result
        End Function

        ''' <summary>Ob der Server einen Titel herausgibt, der eben noch zu holen war.</summary>
        Private Shared Async Function DeliversAsync(trackId As String, server As LyrionServerProfile, cancellationToken As CancellationToken) As Task(Of Boolean)
            If trackId.Length = 0 Then Return False
            Try
                Using response = Await Client.GetAsync(LyrionMediaServerService.DownloadUrl(trackId, server), HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    Return response.IsSuccessStatusCode
                End Using
            Catch ex As Exception
                DiagnosticLogService.LogAlways("Lyrion.Sync", ex.Message)
                Return False
            End Try
        End Function

        ''' <summary>Ob eine ueberzaehlige Datei die fruehere Fassung eines Titels sein kann: gleicher
        ''' Dateiname, gleiche Groesse oder derselbe oberste Ordner. Lieber zu oft als zu selten.</summary>
        Private Shared Function MayBeSameTitle(track As SyncTrack, entry As LyrionSyncManifest.Line) As Boolean
            Return track.Size = entry.Size OrElse
                String.Equals(Path.GetFileName(track.RelativePath), Path.GetFileName(entry.Path), StringComparison.OrdinalIgnoreCase) OrElse
                String.Equals(TopFolder(track.RelativePath), TopFolder(entry.Path), StringComparison.OrdinalIgnoreCase)
        End Function

        Private Shared Function TopFolder(relative As String) As String
            Dim cut = relative.IndexOf(Path.DirectorySeparatorChar)
            Return If(cut < 0, String.Empty, relative.Substring(0, cut))
        End Function

        ''' <summary>Holt einen Titel. Erst neben das Ziel unter ".part", dann an Ort und Stelle -
        ''' ein Abbruch mitten im Laden hinterlaesst so keine halbe Datei, die beim naechsten Lauf
        ''' fuer vollstaendig gehalten wird. Scheitert es, verschwindet die ".part" gleich wieder; nach
        ''' einem Absturz raeumt sie der naechste Lauf weg, welche seine sind, steht in der Liste.</summary>
        Private Shared Async Function FetchAsync(plan As SyncPlan, track As SyncTrack, server As LyrionServerProfile, cancellationToken As CancellationToken) As Task
            Dim target = Path.Combine(plan.TargetRoot, track.RelativePath)
            Directory.CreateDirectory(Path.GetDirectoryName(target))
            Dim temporary = target & PartialSuffix
            plan.Manifest.NoteStarted(track.RelativePath)
            Try
                Using response = Await Client.GetAsync(LyrionMediaServerService.DownloadUrl(track.Id, server), HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    response.EnsureSuccessStatusCode()
                    Using source = Await response.Content.ReadAsStreamAsync(cancellationToken),
                          destination = New FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync:=True)
                        Await source.CopyToAsync(destination, cancellationToken)
                    End Using
                End Using
                ' Ohne Freigabe nie ueber etwas hinweg: seit dem Plan kann dort eine Datei entstanden sein.
                File.Move(temporary, target, overwrite:=track.MayReplace)
            Catch
                DeleteAndPrune(plan.TargetRoot, temporary)
                Throw
            End Try
            ' Ohne dieses Aufpraegen truege die Datei die Zeit des Ladens, und der naechste Lauf
            ' hielte sie fuer veraendert - er lade jedes Mal alles erneut.
            File.SetLastWriteTimeUtc(target, DateTime.UnixEpoch.AddSeconds(track.ModifiedUnix))
            plan.Manifest.NoteFetched(track.RelativePath, New FileInfo(target))
        End Function

        ''' <summary>Der Pfad unterhalb des Zielordners, aus der Serveradresse eines Titels. Der
        ''' Server nennt seine Medienordner selbst (<c>pref mediadirs</c>); der laengste passende
        ''' gewinnt, denn lagen zwei ineinander, geriete das Ziel sonst eine Ebene zu tief. Passt
        ''' keiner, wird nur der fuehrende Schraegstrich abgeworfen - dann steht eine Ebene mehr im
        ''' Ziel, aber nichts geht verloren.</summary>
        Private Shared Function RelativePathOf(url As String, mediaDirs As IEnumerable(Of String)) As String
            If String.IsNullOrEmpty(url) OrElse Not url.StartsWith("file://", StringComparison.OrdinalIgnoreCase) Then Return String.Empty
            Dim serverPath = Uri.UnescapeDataString(url.Substring("file://".Length))
            If serverPath.Length = 0 Then Return String.Empty

            Dim best = String.Empty
            For Each folder In If(mediaDirs, Enumerable.Empty(Of String)())
                If String.IsNullOrWhiteSpace(folder) Then Continue For
                Dim prefix = folder.TrimEnd("/"c) & "/"
                If serverPath.StartsWith(prefix, StringComparison.Ordinal) AndAlso prefix.Length > best.Length Then best = prefix
            Next
            Return If(best.Length > 0, serverPath.Substring(best.Length), serverPath.TrimStart("/"c))
        End Function

        Private Shared Function NormalizeRoot(targetRoot As String) As String
            If String.IsNullOrWhiteSpace(targetRoot) Then Return String.Empty
            Try
                Return Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetRoot.Trim()))
            Catch
                Return String.Empty
            End Try
        End Function

        ''' <summary>Ob ein Pfad wirklich unterhalb des Zielordners liegt. Alles, was geloescht
        ''' wird, geht vorher hier durch.
        '''
        ''' <para>Der Parameter heisst NICHT "path": VB unterscheidet keine Gross- und
        ''' Kleinschreibung, ein so benannter Parameter verdeckt die Klasse <see cref="IO.Path"/>
        ''' im ganzen Rumpf. Dieselbe Falle wie in <see cref="CoverArtService"/>.</para></summary>
        Private Shared Function IsInside(root As String, candidate As String) As Boolean
            If String.IsNullOrEmpty(root) OrElse String.IsNullOrEmpty(candidate) Then Return False
            Dim fence = Path.TrimEndingDirectorySeparator(root) & Path.DirectorySeparatorChar
            Return candidate.StartsWith(fence, StringComparison.Ordinal)
        End Function

        ''' <summary>Ob der Pfad selbst oder ein Ordner auf dem Weg dorthin eine Verknuepfung ist. Der
        ''' Zielordner darf eine sein: den hat der Nutzer so gewaehlt.</summary>
        Private Shared Function IsBehindLink(root As String, relative As String, seen As Dictionary(Of String, Boolean)) As Boolean
            Dim folder = Path.GetDirectoryName(relative)
            If Not String.IsNullOrEmpty(folder) Then
                Dim linked As Boolean
                If Not seen.TryGetValue(folder, linked) Then
                    linked = IsBehindLink(root, folder, seen)
                    seen(folder) = linked
                End If
                If linked Then Return True
            End If
            Return FileIdentity.LinkTargetOf(Path.Combine(root, relative)) IsNot Nothing
        End Function

        ''' <summary>Loescht eine eigene Datei und die Ordner, die dadurch leer werden. Leere Ordner,
        ''' aus denen nichts geloescht wurde, gehen den Abgleich nichts an.</summary>
        Private Shared Function DeleteAndPrune(root As String, target As String) As Boolean
            Try
                File.Delete(target)
            Catch ex As Exception
                DiagnosticLogService.LogAlways("Lyrion.Sync", $"{target}: {ex.Message}")
                Return False
            End Try
            Try
                Dim folder = Path.GetDirectoryName(target)
                While IsInside(root, folder) AndAlso Not Directory.EnumerateFileSystemEntries(folder).Any()
                    Directory.Delete(folder)
                    folder = Path.GetDirectoryName(folder)
                End While
            Catch ex As Exception
                DiagnosticLogService.LogAlways("Lyrion.Sync", $"{target}: {ex.Message}")
            End Try
            Return True
        End Function

        Private Shared Function ToUnix(value As Date) As Long
            Return CLng(Math.Floor((value - Date.UnixEpoch).TotalSeconds))
        End Function

        ''' <summary>Eine Datenmenge als Text, wie sie in der Statuszeile steht.</summary>
        Public Shared Function FormatBytes(bytes As Long) As String
            If bytes >= 1024L * 1024L * 1024L Then Return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.0", Globalization.CultureInfo.CurrentCulture) & " GiB"
            If bytes >= 1024L * 1024L Then Return (bytes / (1024.0 * 1024.0)).ToString("0", Globalization.CultureInfo.CurrentCulture) & " MiB"
            Return (bytes / 1024.0).ToString("0", Globalization.CultureInfo.CurrentCulture) & " KiB"
        End Function

    End Class

End Namespace
