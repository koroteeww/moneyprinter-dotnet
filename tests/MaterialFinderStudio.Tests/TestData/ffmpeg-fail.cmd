@echo off
rem Test stub: mimics an ffmpeg binary that writes diagnostics to stderr and exits with a failure code.
echo STUB-ERROR-TEXT simulated ffmpeg failure 1>&2
exit /b 1
