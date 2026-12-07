@echo off
setlocal
set "compiler=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%compiler%" (
    echo .NET Framework C# compiler was not found. 1>&2
    exit /b 1
)
"%compiler%" /nologo /codepage:65001 /optimize+ /target:winexe ^
    /out:"%~dp0plugins\image-channels\bin\ImageChannels.exe" ^
    /reference:System.Drawing.dll /reference:System.Net.Http.dll /reference:System.Security.dll ^
    /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll ^
    "%~dp0src\ImageChannels.cs" "%~dp0src\ImageMcp.cs" "%~dp0src\ImageWindow.cs"
exit /b %errorlevel%
