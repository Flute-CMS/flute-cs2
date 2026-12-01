using SwiftlyS2.Shared;

namespace FluteConnect.Swiftly;

/// A built-in module (modules/*/swiftly): takes its hooks from ISwiftlyCore in its constructor, gets these calls
/// from the plugin's lifecycle.
internal interface ISwiftlyModule
{
    /// SwiftlyS2 calls this again whenever a plugin loads or unloads: another plugin's interfaces may be new.
    void UseSharedInterface(IInterfaceManager interfaces);

    void Unload();
}
