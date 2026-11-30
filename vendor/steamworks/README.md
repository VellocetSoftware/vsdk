# Steamworks redistributables

Both managed assemblies are built from Steamworks.NET 2025.163.0 at
`cde64110bff012829b59cc16fe2c4fc3a0371e8d`, the same revision used by
ANEURISM IV and Grimwar. Build the package's Runtime sources for .NET 10
with both `STEAMWORKS_WIN` and `STEAMWORKS_X64` for Windows x64 or `STEAMWORKS_LIN_OSX` for macOS.
The native libraries come from the corresponding Steamworks.NET package.
The macOS library includes arm64 and x86_64.

Steamworks.NET is licensed under MIT. Valve distributes the native libraries
under the Steamworks SDK terms.
