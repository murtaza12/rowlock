# Records ./collide.ps1: two branches whose migrations collide, and what `rowlock pr-check` says about it.
# Needs: VHS (with ttyd and ffmpeg), git, and RowLock on PATH. No database needed.
# Run from samples/demo:  vhs collide.tape
# 1062x780 at font size 16 is a 110x38 terminal; check with [Console]::WindowWidth if you change the font.

Output media/collide.mp4
Output media/collide.gif

Set Shell "powershell"
Set FontSize 16
Set Width 1062
Set Height 780
Set Padding 20
Set Theme "Catppuccin Mocha"
Set TypingSpeed 60ms

# UTF-8 output, colours on even if the parent shell set NO_COLOR, then a blank screen.
Hide
Type "[Console]::OutputEncoding = [Text.Encoding]::UTF8; Remove-Item env:NO_COLOR -ErrorAction Ignore; Clear-Host"
Enter
Sleep 2s
Show

Sleep 1s
Type "./collide.ps1 rowlock-collision-demo"
Sleep 500ms
Enter
Sleep 18s
