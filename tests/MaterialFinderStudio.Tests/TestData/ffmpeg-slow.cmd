@echo off
rem Test stub: mimics a long-running ffmpeg render (~60 s) so cancellation can be tested.
echo starting slow stub 1>&2
ping -n 61 127.0.0.1 > nul
