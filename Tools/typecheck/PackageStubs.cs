// Signature-only stubs for Unity package APIs used by QuestSandbox, copied from the verified
// package sources (xr.hands 1.5.0, arfoundation 6.1.0, core-utils 2.5.1, inputsystem 1.11.2,
// gltfast 6.12.1, xr.management 4.5.0, xr.openxr 1.14.3, test-framework 1.4.5). Typecheck only.
#pragma warning disable
using System; using System.Threading; using System.Threading.Tasks; using System.Collections.Generic; using UnityEngine;
namespace UnityEngine.XR.Hands {
 public enum XRHandJointID { Invalid=0, BeginMarker=1, Wrist=1, Palm, ThumbMetacarpal, ThumbProximal, ThumbDistal, ThumbTip, IndexMetacarpal, IndexProximal, IndexIntermediate, IndexDistal, IndexTip, MiddleMetacarpal, MiddleProximal, MiddleIntermediate, MiddleDistal, MiddleTip, RingMetacarpal, RingProximal, RingIntermediate, RingDistal, RingTip, LittleMetacarpal, LittleProximal, LittleIntermediate, LittleDistal, LittleTip, EndMarker }
 public struct XRHandJoint { public bool TryGetPose(out Pose pose){pose=default;return false;} }
 public struct XRHand { public bool isTracked {get; internal set;} public XRHandJoint GetJoint(XRHandJointID id)=>default; }
 public class XRHandSubsystem : UnityEngine.ISubsystem { public XRHand leftHand=>default; public XRHand rightHand=>default; public bool running=>false; public void Start(){} public void Stop(){} public void Destroy(){} }
}
namespace UnityEngine.XR.ARSubsystems {
 [Flags] public enum PlaneDetectionMode { None = 0, Horizontal = 1, Vertical = 2, NotAxisAligned = 4 }
 [Flags] public enum PlaneClassifications : uint { None = 0, WallFace = 1u << 4, Floor = 1u << 2, Ceiling = 1u << 3, Table = 1u << 8, InvisibleWallFace = 1u << 9 }
}
namespace UnityEngine.XR.ARFoundation {
 public class ARCameraManager : MonoBehaviour {} public class ARSession : MonoBehaviour {}
 public class ARPlane : MonoBehaviour { public UnityEngine.XR.ARSubsystems.PlaneClassifications classifications => default; public Vector3 center => default; public Vector2 size => default; public Vector3 normal => default; }
 public struct TrackableCollection<T> : IEnumerable<T> { public IEnumerator<T> GetEnumerator() => null; System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => null; }
 public class ARPlaneManager : MonoBehaviour { public UnityEngine.XR.ARSubsystems.PlaneDetectionMode requestedDetectionMode { get; set; } public TrackableCollection<ARPlane> trackables => default; }
}
namespace Unity.XR.CoreUtils {
 public class XROrigin : MonoBehaviour { public enum TrackingOriginMode { NotSpecified, Device, Floor }
  public Camera Camera {get;set;} public GameObject CameraFloorOffsetObject {get;set;} public TrackingOriginMode RequestedTrackingOriginMode {get;set;} }
}
namespace UnityEngine.InputSystem {
 public enum InputActionType { Value, Button, PassThrough }
 public sealed class InputAction { public InputAction(string name = null, InputActionType type = default, string binding = null, string interactions = null, string processors = null, string expectedControlType = null){}
  public void Enable(){} public TValue ReadValue<TValue>() where TValue : struct => default; public UnityEngine.InputSystem.Utilities.ReadOnlyArray<InputControl> controls => default; }
 public class InputControl { public InputDevice device => null; }
 public class InputDevice : InputControl { public string displayName => null; }
 public static class InputActionSetupExtensions { public struct BindingSyntax {} public static BindingSyntax AddBinding(this InputAction action, string path, string interactions = null, string processors = null, string groups = null) => default; }
 public struct InputActionProperty { public InputActionProperty(InputAction action){} }
 public static class CommonUsages { }  // exists in Input System; catches ambiguity with UnityEngine.XR.CommonUsages
}
namespace UnityEngine.InputSystem.Utilities {
 public struct ReadOnlyArray<TValue> { public int Count => 0; public TValue this[int i] => default; }
}
namespace UnityEngine.InputSystem.XR {
 public class TrackedPoseDriver : MonoBehaviour {
  public enum TrackingType { RotationAndPosition, RotationOnly, PositionOnly }
  public enum UpdateType { UpdateAndBeforeRender, Update, BeforeRender }
  public TrackingType trackingType {get;set;} public UpdateType updateType {get;set;} public bool ignoreTrackingState {get;set;}
  public InputActionProperty positionInput {get;set;} public InputActionProperty rotationInput {get;set;} }
}
namespace GLTFast {
 public class ImportSettings { public bool GenerateMipMaps; public int AnisotropicFilterLevel; }
 public class GltfImport : IDisposable {
  public async Task<bool> LoadGltfBinary(byte[] bytes, Uri uri = null, ImportSettings importSettings = null, CancellationToken cancellationToken = default){ await Task.Yield(); return true; }
  public async Task<bool> InstantiateMainSceneAsync(Transform parent, CancellationToken cancellationToken = default){ await Task.Yield(); return true; }
  public void Dispose(){} }
}
namespace UnityEngine.XR.Management {
 public abstract class XRLoader : ScriptableObject {}
 public sealed class XRManagerSettings : ScriptableObject { public IReadOnlyList<XRLoader> activeLoaders => null; }
 public class XRGeneralSettings : ScriptableObject { public static string k_SettingsKey = "com.unity.xr.management.loader_settings"; public XRManagerSettings Manager {get;set;} public bool InitManagerOnStart {get;set;} }
}
namespace UnityEditor.XR.Management {
 public class XRGeneralSettingsPerBuildTarget : ScriptableObject {
  public bool HasSettingsForBuildTarget(UnityEditor.BuildTargetGroup g)=>false; public void CreateDefaultSettingsForBuildTarget(UnityEditor.BuildTargetGroup g){}
  public void SetSettingsForBuildTarget(UnityEditor.BuildTargetGroup g, UnityEngine.XR.Management.XRGeneralSettings s){}
  public UnityEngine.XR.Management.XRGeneralSettings SettingsForBuildTarget(UnityEditor.BuildTargetGroup g)=>null;
  public bool HasManagerSettingsForBuildTarget(UnityEditor.BuildTargetGroup g)=>false; public void CreateDefaultManagerSettingsForBuildTarget(UnityEditor.BuildTargetGroup g){}
  public static UnityEngine.XR.Management.XRGeneralSettings XRGeneralSettingsForBuildTarget(UnityEditor.BuildTargetGroup g)=>null; }
}
namespace UnityEditor.XR.Management.Metadata { public static class XRPackageMetadataStore { public static bool AssignLoader(UnityEngine.XR.Management.XRManagerSettings settings, string loaderTypeName, UnityEditor.BuildTargetGroup buildTargetGroup)=>true; } }
namespace UnityEngine.XR.OpenXR.Features { public abstract class OpenXRFeature : ScriptableObject { public bool enabled {get;set;} } }
namespace UnityEngine.XR.OpenXR.Features.MetaQuestSupport { public class MetaQuestFeature : UnityEngine.XR.OpenXR.Features.OpenXRFeature { public bool ForceRemoveInternetPermission {get;set;} } }
namespace UnityEngine.XR.OpenXR {
 public partial class OpenXRSettings : ScriptableObject { public enum RenderMode { MultiPass, SinglePassInstanced }
  public RenderMode renderMode {get;set;}
  public static OpenXRSettings GetSettingsForBuildTargetGroup(UnityEditor.BuildTargetGroup g)=>null;
  public UnityEngine.XR.OpenXR.Features.OpenXRFeature[] GetFeatures<TFeature>()=>null; }
}
namespace UnityEditor.XR.OpenXR.Features { public static class FeatureHelpers { public static void RefreshFeatures(UnityEditor.BuildTargetGroup group){} } }
namespace UnityEngine.TestTools { [AttributeUsage(AttributeTargets.Method)] public class UnityTestAttribute : Attribute {} }
