Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq

Namespace Services

    ''' <summary>Sagt, ob zwei Pfade dieselbe Datei meinen: ueber Verknuepfungen hinweg und auch dort,
    ''' wo der Datentraeger Gross- und Kleinschreibung nicht unterscheidet. Ein Vergleich der
    ''' Zeichenketten reicht dafuer nicht, und genau an dieser Stelle entscheidet sich, ob eine Datei
    ''' ueberschrieben oder geloescht wird.
    '''
    ''' <para>Eine Instanz gilt fuer EINE Pruefung: sie merkt sich die gelesenen Ordner und saehe
    ''' spaetere Aenderungen nicht.</para></summary>
    Friend NotInheritable Class FileIdentity

        Private Const MaxLinks As Integer = 40
        Private ReadOnly _listings As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)

        Public Function IsSameFile(first As String, second As String) As Boolean
            Return String.Equals(Canonical(first), Canonical(second), StringComparison.Ordinal)
        End Function

        ''' <summary>Der wirkliche Pfad: jede Verknuepfung aufgeloest und jeder Teil so geschrieben,
        ''' wie er auf dem Datentraeger steht.</summary>
        Public Function Canonical(filePath As String) As String
            Dim full = Path.GetFullPath(filePath)
            Dim current = Path.GetPathRoot(full)
            Dim pending As New Stack(Of String)(SplitParts(full.Substring(current.Length)).Reverse())
            Dim links = 0
            While pending.Count > 0
                Dim part = pending.Pop()
                If part = "." Then Continue While
                If part = ".." Then
                    current = If(Path.GetDirectoryName(current), current)
                    Continue While
                End If
                Dim candidate = Path.Combine(current, NameOnDisk(current, part))
                Dim target = LinkTargetOf(candidate)
                If target Is Nothing OrElse links >= MaxLinks Then
                    current = candidate
                    Continue While
                End If
                links += 1
                If Path.IsPathRooted(target) Then
                    current = Path.GetPathRoot(target)
                    target = target.Substring(current.Length)
                End If
                For Each piece In SplitParts(target).Reverse()
                    pending.Push(piece)
                Next
            End While
            Return current
        End Function

        ''' <summary>Wohin eine Verknuepfung zeigt, oder Nothing bei allem, was keine ist.</summary>
        Public Shared Function LinkTargetOf(filePath As String) As String
            Try
                Return New FileInfo(filePath).LinkTarget
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function SplitParts(value As String) As IEnumerable(Of String)
            Return value.Split({Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar}, StringSplitOptions.RemoveEmptyEntries)
        End Function

        ''' <summary>Der Name, wie ihn der Ordner fuehrt. Steht er dort nur in anderer Schreibweise
        ''' und gibt es die Datei trotzdem, unterscheidet der Datentraeger nicht.</summary>
        Private Function NameOnDisk(folder As String, name As String) As String
            Dim names As List(Of String) = Nothing
            If Not _listings.TryGetValue(folder, names) Then
                names = New List(Of String)()
                Try
                    names.AddRange(Directory.EnumerateFileSystemEntries(folder).Select(Function(entry) Path.GetFileName(entry)))
                Catch
                    ' Ein unlesbarer Ordner: dann bleibt es bei der uebergebenen Schreibweise.
                End Try
                _listings(folder) = names
            End If
            If names.Contains(name) Then Return name
            Dim similar = names.FirstOrDefault(Function(entry) String.Equals(entry, name, StringComparison.OrdinalIgnoreCase))
            Return If(similar IsNot Nothing AndAlso Path.Exists(Path.Combine(folder, name)), similar, name)
        End Function

    End Class

End Namespace
