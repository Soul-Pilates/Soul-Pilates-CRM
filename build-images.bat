@echo off
REM ─────────────────────────────────────────────────────────────────────────
REM  Soul Pilates — Build & Export production Docker images
REM
REM  Builds:
REM    soulpilates/backend:latest
REM    soulpilates/frontend:latest
REM  And exports both to ./images/*.tar for manual upload to the prod VPS.
REM
REM  Usage on the prod VPS:
REM    docker load -i soulpilates-backend-latest.tar
REM    docker load -i soulpilates-frontend-latest.tar
REM    docker compose -f docker-compose.prod.yml --env-file prod.env up -d
REM ─────────────────────────────────────────────────────────────────────────

setlocal

if not exist images mkdir images

REM ── Optional override for the API URL baked into the static frontend ──
if "%PUBLIC_API_URL%"=="" set PUBLIC_API_URL=https://new.soulpilates.com.vn

echo.
echo ============================================================
echo  [1/4] Building backend image  ^(soulpilates/backend:latest^)
echo ============================================================
docker build ^
    -t soulpilates/backend:latest ^
    -f SoulPilates.API/Dockerfile ^
    .
if errorlevel 1 goto :error

echo.
echo ============================================================
echo  [2/4] Building frontend image ^(soulpilates/frontend:latest^)
echo  PUBLIC_API_URL = %PUBLIC_API_URL%
echo ============================================================

REM ── Resolve MuscleMapJS junction for Docker ──
REM Docker COPY cannot follow Windows junctions to paths outside the build
REM context. We temporarily replace the junction with a real file copy of
REM the SDK source, then restore the junction after the build.
set "JUNCTION=SoulPilates.Astro\src\lib\MuscleMapJS"
set "SDK_SOURCE=C:\Users\darks\Documents\Source\MuscleMap\MuscleMapJS"

echo   Resolving MuscleMapJS junction -^> real copy...
if exist "%JUNCTION%" rmdir "%JUNCTION%"
robocopy "%SDK_SOURCE%" "%JUNCTION%" /E /NFL /NDL /NJH /NJS /NP >nul 2>&1

docker build ^
    --build-arg PUBLIC_API_URL=%PUBLIC_API_URL% ^
    -t soulpilates/frontend:latest ^
    -f SoulPilates.Astro/Dockerfile ^
    SoulPilates.Astro
set BUILD_ERR=%errorlevel%

REM ── Restore the junction ──
echo   Restoring MuscleMapJS junction...
if exist "%JUNCTION%" rmdir /s /q "%JUNCTION%"
mklink /J "%JUNCTION%" "%SDK_SOURCE%" >nul 2>&1

if %BUILD_ERR% neq 0 goto :error

echo.
echo ============================================================
echo  [3/4] Exporting backend  -> images\soulpilates-backend-latest.tar
echo ============================================================
docker save -o images\soulpilates-backend-latest.tar soulpilates/backend:latest
if errorlevel 1 goto :error

echo.
echo ============================================================
echo  [4/4] Exporting frontend -> images\soulpilates-frontend-latest.tar
echo ============================================================
docker save -o images\soulpilates-frontend-latest.tar soulpilates/frontend:latest
if errorlevel 1 goto :error

echo.
echo ============================================================
echo  DONE.
echo  Upload images\*.tar to the prod VPS, then on the VPS:
echo    docker load -i soulpilates-backend-latest.tar
echo    docker load -i soulpilates-frontend-latest.tar
echo    docker compose -f docker-compose.prod.yml --env-file prod.env up -d
echo ============================================================
goto :eof

:error
echo.
echo BUILD FAILED. See error output above.
exit /b 1
