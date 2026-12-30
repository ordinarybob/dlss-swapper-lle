@echo off

call "%~dp0config.cmd"

rmdir /s /q ..\src\bin\publish\portable\
rmdir /s /q ..\src\obj\

mkdir Output > NUL 2>&1

echo.
echo ################################
echo Compiling app
echo ################################
echo.

set "source_revision_id="
set "source_revision_arg="
if exist "%~dp0..\.git" (
    for /f "delims=" %%i in ('git -C "%~dp0.." rev-parse HEAD 2^>nul') do set "source_revision_id=%%i"
)
if defined source_revision_id set "source_revision_arg=-p:SourceRevisionId=%source_revision_id%"

dotnet publish "%csproj_file%" ^
	--runtime win-x64 ^
    --self-contained ^
    --configuration Release_Portable ^
    -p:PublishDir=bin\publish\portable\ %source_revision_arg% || goto :error

for /r "..\src\bin\publish\portable" %%f in (*.pdb) do del /f /q "%%f"

goto :end

:error
echo.
echo.
echo ERROR: Failed with error code %errorlevel%.
cd "%initial_directory%" > NUL 2>&1
exit /b %errorlevel%

:end
exit /b 0
