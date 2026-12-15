@echo off
rem rebuild-perfcheck.cmd — assert T0 + highway perfcache blobs exist after engine build.
setlocal
call "%~dp0env.cmd" || exit /b 1
if not exist "%LAPLACE_TIER0%" (
  echo ERROR: T0 perfcache blob missing at %LAPLACE_TIER0%
  echo        engine ALL build should have emitted it — check laplace_t0_perfcache target
  exit /b 1
)
if not exist "%LAPLACE_HIGHWAY%" (
  echo ERROR: highway perfcache blob missing at %LAPLACE_HIGHWAY%
  echo        engine ALL build should have emitted it — check laplace_highway_perfcache target
  exit /b 1
)
for %%F in ("%LAPLACE_TIER0%") do echo T0 perfcache ready: %%~zF bytes — %%F
for %%F in ("%LAPLACE_HIGHWAY%") do echo highway perfcache ready: %%~zF bytes — %%F
exit /b 0
