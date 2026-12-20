# ATEM Switchers SDK interface definition

`BMDSwitcherAPI.idl` is the interface definition from the Blackmagic Design ATEM Switchers SDK (license in the file
header: permissive, the notice must stay with copies). The deprecated `Legacy\*.idl` includes are removed.

The CI build compiles it to a type library (MIDL) and generates `lib/Interop.BMDSwitcherAPI.dll` from it, so the
installer contains real ATEM support. On the operator's PC, ChurchLive regenerates the wrapper from the installed
ATEM Software Control at first use (`AtemInterop`), so a newer ATEM Software Control with changed interface IDs
keeps working.
