Imports System
Imports System.Threading.Tasks

Namespace ViewModels

    ''' <summary>Die Sicherheitsabfrage des Fensters. Dasselbe Muster wie in FerrumPix
    ''' (DialogOverlayView): KEIN eigenes Fenster, sondern eine Decke ueber dem Inhalt, die an
    ''' diesen Eigenschaften haengt.
    '''
    ''' <para>Ein eigenes Fenster waere hier das Falsche: FerrumKix traegt seine Fensterleiste
    ''' selbst (<c>WindowDecorations="None"</c>), ein zweites Fenster braechte seine eigene mit und
    ''' saehe fremd aus. Die Decke liegt im selben Rahmen und erbt Farben und Schrift.</para>
    '''
    ''' <para><see cref="ShowConfirmAsync"/> gibt eine Aufgabe zurueck, die erst faellt, wenn
    ''' geantwortet wurde - der Aufrufer liest das Ergebnis also da, wo er gefragt hat, statt es
    ''' ueber einen Rueckruf einzusammeln.</para>
    '''
    ''' <para>Die Texte kommen FERTIG herein. Sie werden hier NICHT noch einmal uebersetzt: sie
    ''' tragen meist schon eingesetzte Zahlen, und ein zweiter Durchgang faende dafuer keinen
    ''' Schluessel mehr.</para></summary>
    Partial Public NotInheritable Class MainWindowViewModel

        Private _dialogCompletion As TaskCompletionSource(Of Boolean?)
        Private _dialogNeedsClick As Boolean
        Private _dialogTitle As String = String.Empty
        Private _dialogMessage As String = String.Empty
        Private _dialogDetails As String = String.Empty
        Private _dialogConfirmText As String = String.Empty
        Private _dialogCancelText As String = String.Empty
        Private _dialogDeclineText As String = String.Empty
        Private _dialogChoices As New List(Of String)()
        Private _dialogSelectedChoice As Integer = -1

        ''' <summary>Ob die offene Frage von selbst kam. Dann bestaetigt Enter sie nicht: wer gerade
        ''' in ein Feld tippt, stimmte sonst dem Loeschen zu, ohne die Frage gelesen zu haben.</summary>
        Public ReadOnly Property DialogNeedsClick As Boolean
            Get
                Return _dialogNeedsClick
            End Get
        End Property

        Public ReadOnly Property IsDialogOpen As Boolean
            Get
                Return _dialogCompletion IsNot Nothing
            End Get
        End Property

        Public Property DialogTitle As String
            Get
                Return _dialogTitle
            End Get
            Private Set(value As String)
                SetField(_dialogTitle, value)
            End Set
        End Property

        Public Property DialogMessage As String
            Get
                Return _dialogMessage
            End Get
            Private Set(value As String)
                SetField(_dialogMessage, value)
            End Set
        End Property

        ''' <summary>Die Auflistung unter der Frage - bei einer Frage nach Eintraegen stehen die
        ''' Eintraege da und nicht nur ihre Anzahl. Wer loeschen soll, will sehen, was.</summary>
        Public Property DialogDetails As String
            Get
                Return _dialogDetails
            End Get
            Private Set(value As String)
                If SetField(_dialogDetails, value) Then RaisePropertyChanged(NameOf(HasDialogDetails))
            End Set
        End Property

        Public ReadOnly Property HasDialogDetails As Boolean
            Get
                Return Not String.IsNullOrWhiteSpace(_dialogDetails)
            End Get
        End Property

        Public Property DialogConfirmText As String
            Get
                Return _dialogConfirmText
            End Get
            Private Set(value As String)
                SetField(_dialogConfirmText, value)
            End Set
        End Property

        Public Property DialogCancelText As String
            Get
                Return _dialogCancelText
            End Get
            Private Set(value As String)
                SetField(_dialogCancelText, value)
            End Set
        End Property

        ''' <summary>Der dritte Knopf, wenn Nein und Abbrechen Verschiedenes heissen. Meist leer, dann
        ''' steht er nicht da.</summary>
        Public Property DialogDeclineText As String
            Get
                Return _dialogDeclineText
            End Get
            Private Set(value As String)
                If SetField(_dialogDeclineText, value) Then RaisePropertyChanged(NameOf(HasDialogDecline))
            End Set
        End Property

        Public ReadOnly Property HasDialogDecline As Boolean
            Get
                Return _dialogDeclineText.Length > 0
            End Get
        End Property

        ''' <summary>Die Moeglichkeiten, wenn nicht nur ja oder nein zur Wahl steht. Leer heisst:
        ''' eine gewoehnliche Sicherheitsabfrage.</summary>
        Public ReadOnly Property DialogChoices As IReadOnlyList(Of String)
            Get
                Return _dialogChoices
            End Get
        End Property

        Public ReadOnly Property HasDialogChoices As Boolean
            Get
                Return _dialogChoices.Count > 0
            End Get
        End Property

        Public Property DialogSelectedChoice As Integer
            Get
                Return _dialogSelectedChoice
            End Get
            Set(value As Integer)
                SetField(_dialogSelectedChoice, value)
            End Set
        End Property

        ''' <summary>Laesst aus mehreren Moeglichkeiten waehlen. Gibt die Stelle der gewaehlten
        ''' zurueck, oder -1 bei Abbruch.</summary>
        Public Async Function ShowChoiceAsync(title As String, message As String, choices As IEnumerable(Of String),
                                              confirmText As String, cancelText As String) As Task(Of Integer)
            Dim mine = If(choices, Enumerable.Empty(Of String)()).ToList()
            _dialogChoices = mine
            RaisePropertyChanged(NameOf(DialogChoices))
            RaisePropertyChanged(NameOf(HasDialogChoices))
            ' Die erste ist vorgewaehlt: eine Frage, bei der erst etwas angeklickt werden muss,
            ' bevor der Knopf etwas tut, wirkt kaputt.
            DialogSelectedChoice = If(_dialogChoices.Count > 0, 0, -1)

            Dim confirmed = Await ShowConfirmAsync(title, message, String.Empty, confirmText, cancelText)
            Dim picked = If(confirmed, _dialogSelectedChoice, -1)

            ' Hat inzwischen eine andere Auswahl diese abgeloest, steht deren Liste da.
            If Not Object.ReferenceEquals(_dialogChoices, mine) Then Return picked
            _dialogChoices = New List(Of String)()
            RaisePropertyChanged(NameOf(DialogChoices))
            RaisePropertyChanged(NameOf(HasDialogChoices))
            Return picked
        End Function

        ''' <summary>Fragt nach und wartet auf die Antwort. True heisst: der Nutzer hat den
        ''' bestaetigenden Knopf gedrueckt.</summary>
        Public Async Function ShowConfirmAsync(title As String, message As String, details As String,
                                               confirmText As String, cancelText As String) As Task(Of Boolean)
            Return If(Await OpenDialog(title, message, details, confirmText, String.Empty, cancelText), False)
        End Function

        ''' <summary>Oeffnet die Frage. True heisst ja, False nein, Nothing abgebrochen.</summary>
        Private Function OpenDialog(title As String, message As String, details As String, confirmText As String,
                                    declineText As String, cancelText As String) As Task(Of Boolean?)
            ' Eine noch offene Frage wird verneint, nicht stehen gelassen: sonst wartete ihr
            ' Aufrufer fuer immer auf eine Antwort, die niemand mehr geben kann.
            _dialogCompletion?.TrySetResult(False)

            _dialogNeedsClick = False
            DialogTitle = title
            DialogMessage = message
            DialogDetails = details
            DialogConfirmText = confirmText
            DialogDeclineText = declineText
            DialogCancelText = cancelText
            _dialogCompletion = New TaskCompletionSource(Of Boolean?)()
            RaisePropertyChanged(NameOf(IsDialogOpen))
            Return _dialogCompletion.Task
        End Function

        ''' <summary>Dieselbe Rueckfrage fuer Anlaesse, die nicht vom letzten Handgriff kommen: ein
        ''' laufender Abgleich, eine von aussen geoeffnete Wiedergabeliste. Sie wartet, bis eine schon
        ''' offene Frage beantwortet ist, statt sie zu verneinen.</summary>
        Public Async Function ShowConfirmWhenFreeAsync(title As String, message As String, details As String,
                                                       confirmText As String, cancelText As String) As Task(Of Boolean)
            Return If(Await ShowDecisionWhenFreeAsync(title, message, details, confirmText, String.Empty, cancelText), False)
        End Function

        ''' <summary>Wie <see cref="ShowConfirmWhenFreeAsync"/>, aber mit einem eigenen Knopf fuer Nein.
        ''' Nothing heisst: abgebrochen.</summary>
        Public Async Function ShowDecisionWhenFreeAsync(title As String, message As String, details As String, confirmText As String,
                                                        declineText As String, cancelText As String) As Task(Of Boolean?)
            While _dialogCompletion IsNot Nothing
                Await _dialogCompletion.Task
                ' Verdraengt eine andere Frage die offene, laeuft es hier weiter, BEVOR die neue
                ' eingetragen ist. Ohne diese Runde kreiste die Schleife um die schon beantwortete.
                Await Task.Yield()
            End While
            Dim answer = OpenDialog(title, message, details, confirmText, declineText, cancelText)
            _dialogNeedsClick = True
            Return Await answer
        End Function

        Public Sub ConfirmDialog()
            CompleteDialog(True)
        End Sub

        Public Sub DeclineDialog()
            CompleteDialog(False)
        End Sub

        Public Sub CancelDialog()
            CompleteDialog(Nothing)
        End Sub

        Private Sub CompleteDialog(answer As Boolean?)
            Dim completion = _dialogCompletion
            If completion Is Nothing Then Return
            _dialogCompletion = Nothing
            RaisePropertyChanged(NameOf(IsDialogOpen))
            completion.TrySetResult(answer)
        End Sub

    End Class

End Namespace
