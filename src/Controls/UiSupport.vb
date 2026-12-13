Imports System.Globalization
Imports System.Runtime.CompilerServices

Public Class MyPageLeft
    Inherits Grid
End Class

Public Class MyPageRight
    Inherits AdornerDecorator
End Class

Public Class MyImage
    Inherits Image
End Class

Public Module PreviewCommands
    Public ReadOnly PreviewOnly As New RoutedCommand(NameOf(PreviewOnly), GetType(PreviewCommands))
End Module

Public Class MultiplicationConverter
    Implements IValueConverter

    Public Function Convert(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.Convert
        Return New CornerRadius(CDbl(value) * Double.Parse(CStr(parameter), CultureInfo.InvariantCulture))
    End Function

    Public Function ConvertBack(value As Object, targetType As Type, parameter As Object, culture As CultureInfo) As Object Implements IValueConverter.ConvertBack
        Throw New NotSupportedException()
    End Function
End Class

Friend Module UiSupport
    Private nextId As Integer
    Friend ReadOnly Color1 As MyColor = "#343d4a"
    Friend ReadOnly Color7 As MyColor = "#e0eafd"
    Friend ReadOnly Color8 As MyColor = "#eaf2fe"
    Friend ReadOnly ColorBg1 As MyColor = "#bee0eafd"
    Friend ReadOnly ColorGray1 As MyColor = "#404040"
    Friend ReadOnly ColorGray4 As MyColor = "#a6a6a6"
    Friend ReadOnly ColorGray5 As MyColor = "#cccccc"
    Friend ReadOnly ColorSemiTransparent As MyColor = "#01eaf2fe"
    Friend Const AniSpeed As Double = 1

    Friend Function GetUuid() As Integer
        Return Interlocked.Increment(nextId)
    End Function

    Friend Function GetTimeMs() As Long
        Return Environment.TickCount64
    End Function

    Friend Function GetWPFSize(pixels As Double) As Double
        Dim window = Application.Current.MainWindow
        Return If(window Is Nothing, pixels, pixels / VisualTreeHelper.GetDpi(window).DpiScaleX)
    End Function

    Friend Sub RunInUi(action As Action, Optional deferred As Boolean = False)
        If deferred Then
            Application.Current.Dispatcher.BeginInvoke(action)
        Else
            Application.Current.Dispatcher.Invoke(action)
        End If
    End Sub

    <Extension>
    Friend Function Clamp(value As Double, minimum As Double, maximum As Double) As Double
        Return Math.Clamp(value, minimum, maximum)
    End Function

    <Extension>
    Friend Function Clamp(value As Integer, minimum As Integer, maximum As Integer) As Integer
        Return Math.Clamp(value, minimum, maximum)
    End Function

    <Extension>
    Friend Function EndsWithF(value As String, suffix As String, ignoreCase As Boolean) As Boolean
        Return value.EndsWith(suffix, If(ignoreCase, StringComparison.OrdinalIgnoreCase, StringComparison.Ordinal))
    End Function

    Friend Function Lerp(a As Double, b As Double, amount As Double) As Double
        Return a + (b - a) * amount
    End Function
End Module
