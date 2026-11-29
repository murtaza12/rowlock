# Records `rowlock status` against the four demo databases.
# Needs: VHS (with ttyd and ffmpeg), RowLock on PATH, and the demo running (docker compose up -d; docker compose wait seed).
# Run from samples/demo:  vhs status.tape
# 1062x780 at font size 16 is a 110x38 terminal; check with [Console]::WindowWidth if you change the font.

Output media/status.mp4
Output media/status.gif

Set Shell "powershell"
Set FontSize 16
Set Width 1062
Set Height 780
Set Padding 20
Set Theme "Catppuccin Mocha"
Set TypingSpeed 60ms

# UTF-8 so the table's box drawing renders; colours on even if the parent shell set NO_COLOR;
# point RowLock at the demo databases; start from a blank screen.
Hide
Type "[Console]::OutputEncoding = [Text.Encoding]::UTF8; Remove-Item env:NO_COLOR -ErrorAction Ignore; . ./env.ps1 *> $null; Clear-Host"
Enter
Sleep 2s
Show

Sleep 1s
Type "rowlock status"
Sleep 500ms
Enter
Sleep 12s
