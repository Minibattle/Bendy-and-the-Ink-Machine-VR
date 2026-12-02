@echo off
rem Builds bendyvr_xr.dll (the OpenXR backend) into ..\lib with the Visual Studio C compiler.
call "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
cd /d "%~dp0"
cl /nologo /O2 /W3 /LD /MT bendyvr_xr.c /Fe:..\lib\bendyvr_xr.dll /link d3d11.lib dxguid.lib
del /q bendyvr_xr.obj ..\lib\bendyvr_xr.exp ..\lib\bendyvr_xr.lib 2>nul
