Imports System.Globalization
Imports Avalonia.Controls
Imports Avalonia.Data
Imports Avalonia.Data.Converters
Imports Avalonia.Markup.Xaml
Imports Avalonia.Media
Imports FerrumKix.Services

Namespace Controls

    ''' <summary>Die Wahl der Farbstärke als Reihe aus fünf gleich breiten Farbproben (100, 75, 50, 25
    ''' und 0 Prozent), je mit der Zahl darunter; die gewählte trägt den Akzentrahmen. Übernommen
    ''' aus FerrumPix.
    '''
    ''' <para>Es bringt keine eigenen Eigenschaften mit, sondern erbt den MainWindowViewModel als
    ''' Datenkontext und bindet an SetAccentStrengthCommand, IsAccentStrengthNN und AccentColor. Die
    ''' Proben folgen damit der gewählten Akzentfarbe sofort.</para></summary>
    Public Class AccentStrengthPicker
        Inherits UserControl

        Public Sub New()
            AvaloniaXamlLoader.Load(Me)
        End Sub
    End Class

    ''' <summary>Akzentfarbe (Hex aus AccentColor) und Stufe (ConverterParameter) ergeben den Pinsel
    ''' einer Farbprobe. Gerechnet wird mit <see cref="AccentColorService.DerivedColor"/>, also wie
    ''' FP.Accent: die Probe der gewählten Stufe hat genau die Farbe, die die Oberfläche danach trägt,
    ''' und bei 0 das Grau gleicher Helligkeit.</summary>
    Public Class AccentStrengthBrushConverter
        Implements IValueConverter

        Public Shared ReadOnly Instance As New AccentStrengthBrushConverter()

        Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
            Dim hex = TryCast(value, String)
            Dim strength As Integer
            If String.IsNullOrEmpty(hex) OrElse
               Not Integer.TryParse(System.Convert.ToString(parameter, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, strength) Then
                Return BindingOperations.DoNothing
            End If
            Return New SolidColorBrush(AccentColorService.DerivedColor(hex, strength))
        End Function

        Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
            Return BindingOperations.DoNothing
        End Function
    End Class

End Namespace
