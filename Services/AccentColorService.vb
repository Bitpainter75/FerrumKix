Imports System
Imports System.Globalization
Imports Avalonia
Imports Avalonia.Media

Namespace Services

    ''' <summary>Setzt die Akzentfarbe der Anwendung zur Laufzeit.
    '''
    ''' <para>Anders als in FerrumPix haengt hier MEHR an dieser einen Farbe: der Wiedergabeknopf
    ''' ist mit ihr gefuellt, und die Zeile des laufenden Titels ist mit ihr eingefaerbt. Die Farben
    ''' dafuer werden aus der Akzentfarbe abgeleitet statt eigens eingestellt - sonst muesste man
    ''' nach jedem Wechsel der Akzentfarbe weitere von Hand nachziehen.</para>
    '''
    ''' <para>Gemischt wird gegen Schwarz und Weiss, nicht gegen den Hintergrund: der Abstand
    ''' zwischen Flaeche und Schrift soll bei jeder Farbe derselbe bleiben. Die Pinsel stehen
    ''' trotzdem in denselben Ressourcen wie die Farben des Erscheinungsbildes - der Dienst laeuft
    ''' deshalb auch nach jedem Wechsel des Bildes erneut, siehe <see cref="ThemeService"/>.</para></summary>
    Public NotInheritable Class AccentColorService
        Private Sub New()
        End Sub

        ''' <summary>Die Farben zur Auswahl. Die erste ist die der Auslieferung und dieselbe wie in
        ''' FerrumPix, das Gelb ebenfalls.</summary>
        Public Shared ReadOnly Palette As String() = {
            "#F08A1A", "#E4572E", "#D64550", "#C2478F",
            "#8A5CF0", "#3A7BD5", "#1FA9A0", "#3FA34D", "#FACC15", "#8C8C8C"
        }

        ''' <summary>Die Stufen der Farbstaerke in Prozent, wie in FerrumPix.</summary>
        Public Shared ReadOnly StrengthLevels As Integer() = {100, 75, 50, 25, 0}

        Public Shared ReadOnly Property Current As String = "#F08A1A"

        ''' <summary>Nimmt nur eine Farbe in der Form #RRGGBB an. Alles andere faellt auf die Farbe
        ''' der Auslieferung zurueck: eine unlesbare Einstellungsdatei darf die Oberflaeche nicht
        ''' unbrauchbar machen.</summary>
        Public Shared Function Normalize(value As String) As String
            Dim text = If(value, String.Empty).Trim()
            If text.Length <> 7 OrElse Not text.StartsWith("#", StringComparison.Ordinal) Then Return "#F08A1A"
            Dim number As Integer
            If Not Integer.TryParse(text.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, number) Then Return "#F08A1A"
            Return text.ToUpperInvariant()
        End Function

        ''' <summary>Die Farbstaerke auf eine der angebotenen Stufen. Alles dazwischen wird auf die
        ''' NAECHSTGELEGENE gezogen, nicht auf die volle Staerke zurueckgesetzt: eine krumme Zahl kommt
        ''' aus einer von Hand bearbeiteten Einstellungsdatei, und dort war etwas gemeint.</summary>
        Public Shared Function NormalizeStrength(value As Integer) As Integer
            Dim best = 100
            Dim distance = Integer.MaxValue
            For Each level In StrengthLevels
                Dim d = Math.Abs(level - value)
                If d < distance Then
                    distance = d
                    best = level
                End If
            Next
            Return best
        End Function

        Public Shared Sub Apply(accent As String, strength As Integer)
            Dim app = Application.Current
            If app Is Nothing Then Return

            Dim hex = Normalize(accent)
            _Current = hex
            ' EINMAL hier, nicht an jeder Verwendung: unter dieser Zeile ist "base" die Farbe, wie
            ' sie wirken soll, und alles Abgeleitete - Fussleiste, laufende Zeile, Logo - erbt die
            ' Abschwaechung von selbst.
            Dim base = WithStrength(Color.Parse(hex), NormalizeStrength(strength))

            SetBrush(app, "FP.Accent", base)
            SetBrush(app, "FP.Accent.Light", Mix(base, Colors.White, 0.18))
            SetBrush(app, "FP.Accent.Dark", Mix(base, Colors.Black, 0.24))
            SetBrush(app, "FP.Accent.Dim", Mix(base, Color.Parse("#0B0E11"), 0.78))
            SetBrush(app, "FP.Text.Accent", base)
            app.Resources("FP.Logo") = AccentLogoService.GetTintedLogo($"#{base.R:X2}{base.G:X2}{base.B:X2}")

            ' Die Fluent-Vorlagen lesen diese Schluessel unmittelbar. SystemControlHighlightAccentBrush
            ' allein reicht nicht: die Checkbox und der Optionsbutton haben ihre Akzentpinsel beim
            ' Aufbau des Fluent-Themas bereits daraus abgeleitet und behalten sonst Orange.
            SetBrush(app, "CheckBoxCheckBackgroundFillChecked", base)
            SetBrush(app, "CheckBoxCheckBackgroundStrokeChecked", base)
            SetBrush(app, "CheckBoxCheckBackgroundFillCheckedPointerOver", Mix(base, Colors.White, 0.18))
            SetBrush(app, "CheckBoxCheckBackgroundStrokeCheckedPointerOver", Mix(base, Colors.White, 0.18))
            SetBrush(app, "CheckBoxCheckBackgroundFillCheckedPressed", Mix(base, Colors.Black, 0.24))
            SetBrush(app, "CheckBoxCheckBackgroundStrokeCheckedPressed", Mix(base, Colors.Black, 0.24))

            ' Das Haekchen steht AUF der Akzentfarbe: fest Weiss war auf Gelb kaum zu sehen. Dieselbe
            ' Regel wie in FerrumPix, siehe OnAccentColor.
            Dim onAccent = OnAccentColor(base)
            SetBrush(app, "FP.OnAccent", onAccent)
            For Each key In {"CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver",
                             "CheckBoxCheckGlyphForegroundCheckedPressed", "CheckBoxCheckGlyphForegroundIndeterminate",
                             "CheckBoxCheckGlyphForegroundIndeterminatePointerOver",
                             "CheckBoxCheckGlyphForegroundIndeterminatePressed"}
                SetBrush(app, key, onAccent)
            Next

            SetBrush(app, "RadioButtonOuterEllipseCheckedStroke", base)
            SetBrush(app, "RadioButtonCheckGlyphFill", base)
            SetBrush(app, "RadioButtonOuterEllipseCheckedStrokePointerOver", Mix(base, Colors.White, 0.18))
            SetBrush(app, "RadioButtonCheckGlyphFillPointerOver", Mix(base, Colors.White, 0.18))
            SetBrush(app, "RadioButtonOuterEllipseCheckedStrokePressed", Mix(base, Colors.Black, 0.24))
            SetBrush(app, "RadioButtonCheckGlyphFillPressed", Mix(base, Colors.Black, 0.24))

            ' Das Symbol im gefuellten Wiedergabeknopf und die Schrift auf den Akzentknoepfen. Sie
            ' bleibt in JEDEM Bild ein sehr dunkler Ton derselben Farbe: der Knopf traegt die
            ' Akzentfarbe, nicht den Grund, und darauf ist Dunkel bei jeder Farbe der Auswahl
            ' lesbar.
            SetBrush(app, "FP.Footer.OnAccent", Mix(base, Colors.Black, 0.82))

            ' Die Zeile des laufenden Titels. Alle vier Erscheinungsbilder tragen helle Schrift,
            ' der Balken geht deshalb in jedem nach Schwarz - und zwar so weit, dass er nie heller
            ' wird als beim Orange ab Werk. Mit der festen Haelfte stand Gelb als helles Oliv da,
            ' auf dem die graue Formatzeile kaum zu lesen war.
            Dim darken = PlayingRowDarkening(base)
            SetBrush(app, "FP.Row.Playing", Mix(base, Colors.Black, darken))
            SetBrush(app, "FP.Row.PlayingHover", Mix(base, Colors.Black, darken - 0.08))

            ' DAS STANDARDERSCHEINUNGSBILD HOLT SEINE FARBE WOANDERS HER. Aufklapplisten und
            ' Untermenues sind eigene Popups und lesen nicht unsere Schluessel, sondern die des
            ' Fluent-Themas. In FerrumPix stand deshalb nach einem Farbwechsel das Untermenue in
            ' der alten Farbe da. Dieser eine Schluessel zieht die Hervorhebung nach.
            SetBrush(app, "SystemControlHighlightAccentBrush", base)
        End Sub

        ''' <summary>Die Akzentfarbe, wie sie bei einer Stufe wirkt: dieselbe Rechnung wie in Apply. Die
        ''' Proben der Farbstaerke in den Einstellungen zeigen damit genau die Farbe, die die Oberflaeche
        ''' danach traegt.</summary>
        Public Shared Function DerivedColor(accent As String, strength As Integer) As Color
            Return WithStrength(Color.Parse(Normalize(accent)), NormalizeStrength(strength))
        End Function

        ''' <summary>Nimmt einer Farbe die Farbigkeit, ohne ihre HELLIGKEIT anzutasten. 100 laesst sie,
        ''' wie sie ist, 0 macht ein Grau daraus. Uebernommen aus FerrumPix.
        '''
        ''' <para>Gemischt wird gegen das Grau DERSELBEN Helligkeit und nicht gegen den Hintergrund: nur
        ''' so bleibt der Kontrast erhalten. Wer die Farbe zuruecknimmt, will eine ruhigere Oberflaeche,
        ''' nicht eine, auf der die Hervorhebung verschwindet. Die Gewichte sind die der wahrgenommenen
        ''' Helligkeit (Rec. 601); ein einfacher Mittelwert machte Blau zu hell und Gruen zu
        ''' dunkel.</para></summary>
        Private Shared Function WithStrength(color As Color, strength As Integer) As Color
            Dim amount = Math.Clamp(strength, 0, 100) / 100.0
            If amount >= 1.0 Then Return color
            Dim luminance = CByte(Math.Round(Math.Clamp(0.299 * color.R + 0.587 * color.G + 0.114 * color.B, 0, 255)))
            Dim gray = Color.FromArgb(color.A, luminance, luminance, luminance)
            ' Von GRAU in Richtung Farbe: bei amount = 0 bleibt das Grau stehen.
            Return Mix(gray, color, amount)
        End Function

        ''' <summary>Weiss oder Dunkel fuer Schrift und Zeichen auf einer Flaeche in der Akzentfarbe, nach
        ''' dem Kontrastverhaeltnis der WCAG. Uebernommen aus FerrumPix: Weiss bleibt, solange es
        ''' mindestens 2,2 : 1 erreicht. Das haelt das Orange ab Werk (2,5 : 1) bei Weiss; Gelb (etwa
        ''' 1,6 : 1) bekommt die dunkle Schrift.</summary>
        Friend Shared Function OnAccentColor(accent As Color) As Color
            Dim contrastWhite = 1.05 / (RelativeLuminance(accent) + 0.05)
            Return If(contrastWhite >= 2.2, Colors.White, Color.Parse("#0B0E11"))
        End Function

        ''' <summary>Wie weit die Zeile des laufenden Titels nach Schwarz geht: mindestens die Haelfte,
        ''' bei hellen Farben mehr, bis sie nicht heller ist als das Orange ab Werk bei der Haelfte.
        ''' Fuer alle uebrigen Farben der Auswahl bleibt es bei der Haelfte.</summary>
        Private Shared Function PlayingRowDarkening(accent As Color) As Double
            Dim limit = RelativeLuminance(Mix(Color.Parse("#F08A1A"), Colors.Black, 0.5))
            Dim amount = 0.5
            While amount < 0.85 AndAlso RelativeLuminance(Mix(accent, Colors.Black, amount)) > limit
                amount += 0.01
            End While
            Return amount
        End Function

        Private Shared Function RelativeLuminance(color As Color) As Double
            Dim toLinear = Function(channel As Byte) As Double
                               Dim c = channel / 255.0
                               Return If(c <= 0.04045, c / 12.92, Math.Pow((c + 0.055) / 1.055, 2.4))
                           End Function
            Return 0.2126 * toLinear(color.R) + 0.7152 * toLinear(color.G) + 0.0722 * toLinear(color.B)
        End Function

        Private Shared Sub SetBrush(app As Application, key As String, color As Color)
            app.Resources(key) = New SolidColorBrush(color)
        End Sub

        ''' <summary><paramref name="amount"/> ist der Anteil des Ziels: 0 laesst die Farbe, 1 macht
        ''' das Ziel daraus.</summary>
        Private Shared Function Mix(color As Color, target As Color, amount As Double) As Color
            amount = Math.Clamp(amount, 0, 1)
            Return Color.FromArgb(
                color.A,
                CByte(Math.Round(color.R + (CInt(target.R) - CInt(color.R)) * amount)),
                CByte(Math.Round(color.G + (CInt(target.G) - CInt(color.G)) * amount)),
                CByte(Math.Round(color.B + (CInt(target.B) - CInt(color.B)) * amount)))
        End Function

    End Class

End Namespace
