#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""一次性提取脚本：GDScript → C# 契约空壳（C0 波次）。

只做「声明搬运」：class_name / extends / signal / enum / const / var / func。
函数体一律 `throw new NotImplementedException("TODO 移植 <源>:<行号>");`。

用法：
    python tools/gd2cs_skeleton.py --survey   # 只出统计与「拿不准」清单，不写文件
    python tools/gd2cs_skeleton.py --write    # 生成 .cs（同路径同名）
    python tools/gd2cs_skeleton.py --check    # 源与生成物逐项对账

约定：本脚本不进 src/、不进 .csproj；产出的 .cs 需人工核对继承链与信号。
"""

import os
import re
import sys

SRC_ROOT = r"C:\Users\zhuziyue321\Desktop\pvz-dream-refactor"
DST_ROOT = r"C:\Users\zhuziyue321\Desktop\pvz-godot-csharp"
SCOPE = [
    "src/core/entity",
    "src/core/plant",
    "src/core/zombie",
    "src/core/bullet",
    "src/core/card",
    "src/core/effect",
    "src/core/particle",
    "src/core/reanim",
]

# GodotSharp.dll 里的 public 类型（Godot 命名空间）：用来区分「引擎类型」与「未知类型」
GODOT_TYPES = set("""Aabb AcceptDialog AccessibilityServer AccessibilityServerInstance AesContext
AimModifier3D AnimatableBody2D AnimatableBody3D AnimatedSprite2D AnimatedSprite3D AnimatedTexture
Animation AnimationLibrary AnimationMixer AnimationNode AnimationNodeAdd2 AnimationNodeAdd3
AnimationNodeAnimation AnimationNodeBlend2 AnimationNodeBlend3 AnimationNodeBlendSpace1D
AnimationNodeBlendSpace2D AnimationNodeBlendTree AnimationNodeExtension AnimationNodeOneShot
AnimationNodeOutput AnimationNodeStateMachine AnimationNodeStateMachinePlayback
AnimationNodeStateMachineTransition AnimationNodeSub2 AnimationNodeSync AnimationNodeTimeScale
AnimationNodeTimeSeek AnimationNodeTransition AnimationPlayer AnimationRootNode AnimationTree Area2D
Area3D AreaLight3D ArrayMesh ArrayOccluder3D AspectRatioContainer AStar2D AStar3D AStarGrid2D
AtlasTexture AudioBusLayout AudioEffect AudioEffectAmplify AudioEffectBandLimitFilter
AudioEffectBandPassFilter AudioEffectCapture AudioEffectChorus AudioEffectCompressor AudioEffectDelay
AudioEffectDistortion AudioEffectEQ AudioEffectEQ10 AudioEffectEQ21 AudioEffectEQ6 AudioEffectFilter
AudioEffectHardLimiter AudioEffectHighPassFilter AudioEffectHighShelfFilter AudioEffectInstance
AudioEffectLimiter AudioEffectLowPassFilter AudioEffectLowShelfFilter AudioEffectNotchFilter
AudioEffectPanner AudioEffectPhaser AudioEffectPitchShift AudioEffectRecord AudioEffectReverb
AudioEffectSpectrumAnalyzer AudioEffectSpectrumAnalyzerInstance AudioEffectStereoEnhance
AudioListener2D AudioListener3D AudioSample AudioSamplePlayback AudioServer AudioServerInstance
AudioStream AudioStreamGenerator AudioStreamGeneratorPlayback AudioStreamInteractive
AudioStreamMicrophone AudioStreamMP3 AudioStreamOggVorbis AudioStreamPlayback
AudioStreamPlaybackInteractive AudioStreamPlaybackOggVorbis AudioStreamPlaybackPlaylist
AudioStreamPlaybackPolyphonic AudioStreamPlaybackResampled AudioStreamPlaybackSynchronized
AudioStreamPlayer AudioStreamPlayer2D AudioStreamPlayer3D AudioStreamPlaylist AudioStreamPolyphonic
AudioStreamRandomizer AudioStreamSynchronized AudioStreamWav AwaitTweener BackBufferCopy BaseButton
BaseMaterial3D Basis Bitmap BlitMaterial Bone2D BoneAttachment3D BoneConstraint3D BoneMap
BoneTwistDisperser3D BoxContainer BoxMesh BoxOccluder3D BoxShape3D Button ButtonGroup Callable
CallbackTweener Camera2D Camera3D CameraAttributes CameraAttributesPhysical CameraAttributesPractical
CameraFeed CameraServer CameraServerInstance CameraTexture CanvasGroup CanvasItem CanvasItemMaterial
CanvasLayer CanvasModulate CanvasTexture CapsuleMesh CapsuleShape2D CapsuleShape3D Ccdik3D
CenterContainer ChainIK3D CharacterBody2D CharacterBody3D CharFXTransform CheckBox CheckButton
CircleShape2D ClassDB ClassDBInstance ClockDirection CodeEdit CodeHighlighter CollisionObject2D
CollisionObject3D CollisionPolygon2D CollisionPolygon3D CollisionShape2D CollisionShape3D Color
ColorPalette ColorPicker ColorPickerButton ColorRect Colors Compositor CompositorEffect
CompressedCubemap CompressedCubemapArray CompressedTexture2D CompressedTexture2DArray
CompressedTexture3D CompressedTextureLayered ConcavePolygonShape2D ConcavePolygonShape3D
ConeTwistJoint3D ConfigFile ConfirmationDialog Container Control ConvertTransformModifier3D
ConvexPolygonShape2D ConvexPolygonShape3D CopyTransformModifier3D Corner CpuParticles2D CpuParticles3D
Crypto CryptoKey CsgBox3D CsgCombiner3D CsgCylinder3D CsgMesh3D CsgPolygon3D CsgPrimitive3D CsgShape3D
CsgSphere3D CsgTorus3D CSharpScript Cubemap CubemapArray Curve Curve2D Curve3D CurveTexture
CurveXyzTexture CylinderMesh CylinderShape3D DampedSpringJoint2D Decal DirAccess DirectionalLight2D
DirectionalLight3D DisplayServer DisplayServerInstance DpiTexture DrawableTexture2D DtlsServer
EncodedObjectAsId ENetConnection ENetMultiplayerPeer ENetPacketPeer Engine EngineDebugger
EngineDebuggerInstance EngineInstance EngineProfiler Environment Error EulerOrder ExportAttribute
ExportCategoryAttribute ExportGroupAttribute ExportSubgroupAttribute ExportToolButtonAttribute
Expression ExternalTexture Fabrik3D FastNoiseLite FbxDocument FbxState FileAccess FileDialog
FlowContainer FogMaterial FogVolume FoldableContainer FoldableGroup Font FontFile FontVariation
FramebufferCacheRD GD GDExtension GDExtensionManager GDExtensionManagerInstance GDScript
Generic6DofJoint3D Geometry2D Geometry2DInstance Geometry3D Geometry3DInstance GeometryInstance3D
GltfAccessor GltfAnimation GltfBufferView GltfCamera GltfDocument GltfDocumentExtension
GltfDocumentExtensionConvertImporterMesh GltfLight GltfMesh GltfNode GltfObjectModelProperty
GltfPhysicsBody GltfPhysicsShape GltfSkeleton GltfSkin GltfSpecGloss GltfState GltfTexture
GltfTextureSampler GodotObject GodotSynchronizationContext GodotTaskScheduler GodotThread
GpuParticles2D GpuParticles3D GpuParticlesAttractor3D GpuParticlesAttractorBox3D
GpuParticlesAttractorSphere3D GpuParticlesAttractorVectorField3D GpuParticlesCollision3D
GpuParticlesCollisionBox3D GpuParticlesCollisionHeightField3D GpuParticlesCollisionSdf3D
GpuParticlesCollisionSphere3D Gradient GradientTexture1D GradientTexture2D GraphEdit GraphElement
GraphFrame GraphNode GridContainer GridMap GrooveJoint2D HashingContext HBoxContainer
HeightMapShape3D HFlowContainer HingeJoint3D HmacContext HorizontalAlignment HScrollBar HSeparator
HSlider HSplitContainer HttpClient HttpRequest IconAttribute IKModifier3D Image ImageFormatLoader
ImageFormatLoaderExtension ImageTexture ImageTexture3D ImageTextureLayered ImmediateMesh ImporterMesh
ImporterMeshInstance3D InlineAlignment Input InputEvent InputEventAction InputEventFromWindow
InputEventGesture InputEventJoypadButton InputEventJoypadMotion InputEventKey InputEventMagnifyGesture
InputEventMidi InputEventMouse InputEventMouseButton InputEventMouseMotion InputEventPanGesture
InputEventScreenDrag InputEventScreenTouch InputEventShortcut InputEventWithModifiers InputInstance
InputMap InputMapInstance InstancePlaceholder IntervalTweener IP IPInstance ItemList IterateIK3D
JacobianIK3D JavaClass JavaClassWrapper JavaClassWrapperInstance JavaObject JavaScriptBridge
JavaScriptBridgeInstance JavaScriptObject JniSingleton Joint2D Joint3D JointLimitation3D
JointLimitationCone3D JoyAxis JoyButton Json JsonRpc Key KeyLocation KeyModifierMask
KinematicCollision2D KinematicCollision3D Label Label3D LabelSettings Light2D Light3D LightmapGI
LightmapGIData Lightmapper LightmapperRD LightmapProbe LightOccluder2D LimitAngularVelocityModifier3D
Line2D LineEdit LinkButton Logger LookAtModifier3D MainLoop MarginContainer Marker2D Marker3D Marshalls
MarshallsInstance Material Mathf MenuBar MenuButton Mesh MeshConvexDecompositionSettings MeshDataTool
MeshInstance2D MeshInstance3D MeshLibrary MeshTexture MethodFlags MethodTweener MidiMessage MissingNode
MissingResource MobileVRInterface ModifierBoneTarget3D MouseButton MouseButtonMask MovieWriter
MultiMesh MultiMeshInstance2D MultiMeshInstance3D MultiplayerApi MultiplayerApiExtension
MultiplayerPeer MultiplayerPeerExtension MultiplayerSpawner MultiplayerSynchronizer
MustBeVariantAttribute Mutex NativeMenu NativeMenuInstance NavigationAgent2D NavigationAgent3D
NavigationLink2D NavigationLink3D NavigationMesh NavigationMeshGenerator NavigationMeshGeneratorInstance
NavigationMeshSourceGeometryData2D NavigationMeshSourceGeometryData3D NavigationObstacle2D
NavigationObstacle3D NavigationPathQueryParameters2D NavigationPathQueryParameters3D
NavigationPathQueryResult2D NavigationPathQueryResult3D NavigationPolygon NavigationRegion2D
NavigationRegion3D NavigationServer2D NavigationServer2DInstance NavigationServer2DManager
NavigationServer2DManagerInstance NavigationServer3D NavigationServer3DInstance NavigationServer3DManager
NavigationServer3DManagerInstance NinePatchRect Node Node2D Node3D Node3DGizmo NodePath Noise
NoiseTexture2D NoiseTexture3D Occluder3D OccluderInstance3D OccluderPolygon2D OfflineMultiplayerPeer
OggPacketSequence OggPacketSequencePlayback OmniLight3D OptionButton Orientation OrmMaterial3D OS
OSInstance PackedDataContainer PackedDataContainerRef PackedScene PacketPeer PacketPeerDtls
PacketPeerExtension PacketPeerStream PacketPeerUdp Panel PanelContainer PanoramaSkyMaterial Parallax2D
ParallaxBackground ParallaxLayer ParticleProcessMaterial Path2D Path3D PathFollow2D PathFollow3D
PckPacker Performance PerformanceInstance PhysicalBone2D PhysicalBone3D PhysicalBoneSimulator3D
PhysicalSkyMaterial PhysicsBody2D PhysicsBody3D PhysicsDirectBodyState2D PhysicsDirectBodyState2DExtension
PhysicsDirectBodyState3D PhysicsDirectBodyState3DExtension PhysicsDirectSpaceState2D
PhysicsDirectSpaceState2DExtension PhysicsDirectSpaceState3D PhysicsDirectSpaceState3DExtension
PhysicsMaterial PhysicsPointQueryParameters2D PhysicsPointQueryParameters3D PhysicsRayQueryParameters2D
PhysicsRayQueryParameters3D PhysicsServer2D PhysicsServer2DExtension PhysicsServer2DInstance
PhysicsServer2DManager PhysicsServer2DManagerInstance PhysicsServer3D PhysicsServer3DExtension
PhysicsServer3DInstance PhysicsServer3DManager PhysicsServer3DManagerInstance
PhysicsServer3DRenderingServerHandler PhysicsShapeQueryParameters2D PhysicsShapeQueryParameters3D
PhysicsTestMotionParameters2D PhysicsTestMotionParameters3D PhysicsTestMotionResult2D
PhysicsTestMotionResult3D PinJoint2D PinJoint3D PlaceholderCubemap PlaceholderCubemapArray
PlaceholderMaterial PlaceholderMesh PlaceholderTexture2D PlaceholderTexture2DArray PlaceholderTexture3D
PlaceholderTextureLayered Plane PlaneMesh PointLight2D PointMesh Polygon2D PolygonOccluder3D
PolygonPathFinder Popup PopupMenu PopupPanel PortableCompressedTexture2D PrimitiveMesh PrismMesh
ProceduralSkyMaterial ProgressBar Projection ProjectSettings ProjectSettingsInstance PropertyHint
PropertyTweener PropertyUsageFlags QuadMesh QuadOccluder3D Quaternion RandomNumberGenerator Range
RayCast2D RayCast3D RDAccelerationStructureGeometry RDAccelerationStructureInstance RDAttachmentFormat
RDFramebufferPass RDHitGroup RDPipelineColorBlendState RDPipelineColorBlendStateAttachment
RDPipelineDepthStencilState RDPipelineMultisampleState RDPipelineRasterizationState RDPipelineShader
RDPipelineSpecializationConstant RDSamplerState RDShaderFile RDShaderSource RDShaderSpirV
RDTextureFormat RDTextureView RDUniform RDVertexAttribute Rect2 Rect2I RectangleShape2D RefCounted
ReferenceRect ReflectionProbe RegEx RegExMatch RemoteTransform2D RemoteTransform3D RenderData
RenderDataExtension RenderDataRD RenderingDevice RenderingServer RenderingServerInstance
RenderSceneBuffers RenderSceneBuffersConfiguration RenderSceneBuffersExtension RenderSceneBuffersRD
RenderSceneData RenderSceneDataExtension RenderSceneDataRD Resource ResourceFormatLoader
ResourceFormatSaver ResourceImporter ResourceLoader ResourceLoaderInstance ResourcePreloader
ResourceSaver ResourceSaverInstance ResourceUid ResourceUidInstance RetargetModifier3D
RibbonTrailMesh RichTextEffect RichTextLabel Rid RigidBody2D RigidBody3D RootMotionView RpcAttribute
SceneMultiplayer SceneReplicationConfig SceneState SceneTree SceneTreeTimer Script ScriptBacktrace
ScriptExtension ScriptLanguage ScriptLanguageExtension ScriptPathAttribute ScrollBar ScrollContainer
SegmentShape2D Semaphore SeparationRayShape2D SeparationRayShape3D Separator Shader
ShaderGlobalsOverride ShaderInclude ShaderIncludeDB ShaderMaterial Shape2D Shape3D ShapeCast2D
ShapeCast3D Shortcut Side Signal SignalAttribute SignalAwaiter Skeleton2D Skeleton3D SkeletonIK3D
SkeletonModification2D SkeletonModification2DCcdik SkeletonModification2DFabrik
SkeletonModification2DJiggle SkeletonModification2DLookAt SkeletonModification2DPhysicalBones
SkeletonModification2DStackHolder SkeletonModification2DTwoBoneIK SkeletonModificationStack2D
SkeletonModifier3D SkeletonProfile SkeletonProfileHumanoid Skin SkinReference Sky Slider
SliderJoint3D SocketServer SoftBody3D SphereMesh SphereOccluder3D SphereShape3D SpinBox SplineIK3D
SplitContainer SpotLight3D SpringArm3D SpringBoneCollision3D SpringBoneCollisionCapsule3D
SpringBoneCollisionPlane3D SpringBoneCollisionSphere3D SpringBoneSimulator3D Sprite2D Sprite3D
SpriteBase3D SpriteFrames StandardMaterial3D StaticBody2D StaticBody3D StatusIndicator StreamPeer
StreamPeerBuffer StreamPeerExtension StreamPeerGZip StreamPeerSocket StreamPeerTcp StreamPeerTls
StreamPeerUds StringExtensions StringName StyleBox StyleBoxEmpty StyleBoxFlat StyleBoxLine
StyleBoxTexture SubtweenTweener SubViewport SubViewportContainer SurfaceTool SyntaxHighlighter
SystemFont TabBar TabContainer TcpServer TextEdit TextLine TextMesh TextParagraph TextServer
TextServerAdvanced TextServerDummy TextServerExtension TextServerManager TextServerManagerInstance
Texture Texture2D Texture2DArray Texture2DArrayRD Texture2Drd Texture3D Texture3Drd TextureButton
TextureCubemapArrayRD TextureCubemapRD TextureLayered TextureLayeredRD TextureProgressBar TextureRect
Theme ThemeDB ThemeDBInstance TileData TileMap TileMapLayer TileMapPattern TileSet TileSetAtlasSource
TileSetScenesCollectionSource TileSetSource Time TimeInstance Timer TlsOptions ToolAttribute TorusMesh
TouchScreenButton Transform2D Transform3D Translation TranslationDomain TranslationServer
TranslationServerInstance Tree TreeItem TriangleMesh TubeTrailMesh Tween Tweener TwoBoneIK3D
UdpServer UdsServer UndoRedo UniformSetCacheRD Upnp UpnpDevice Variant VBoxContainer Vector2 Vector2I
Vector3 Vector3I Vector4 Vector4I VehicleBody3D VehicleWheel3D VerticalAlignment VFlowContainer
VideoStream VideoStreamPlayback VideoStreamPlayer VideoStreamTheora Viewport ViewportTexture
VirtualJoystick VisibleOnScreenEnabler2D VisibleOnScreenEnabler3D VisibleOnScreenNotifier2D
VisibleOnScreenNotifier3D VisualInstance3D VisualShader VisualShaderNode VisualShaderNodeBillboard
VisualShaderNodeBooleanConstant VisualShaderNodeBooleanParameter VisualShaderNodeClamp
VisualShaderNodeColorConstant VisualShaderNodeColorFunc VisualShaderNodeColorOp
VisualShaderNodeColorParameter VisualShaderNodeComment VisualShaderNodeCompare
VisualShaderNodeConstant VisualShaderNodeCubemap VisualShaderNodeCubemapParameter
VisualShaderNodeCurveTexture VisualShaderNodeCurveXyzTexture VisualShaderNodeCustom
VisualShaderNodeDerivativeFunc VisualShaderNodeDeterminant VisualShaderNodeDistanceFade
VisualShaderNodeDotProduct VisualShaderNodeExpression VisualShaderNodeFaceForward
VisualShaderNodeFloatConstant VisualShaderNodeFloatFunc VisualShaderNodeFloatOp
VisualShaderNodeFloatParameter VisualShaderNodeFrame VisualShaderNodeFresnel
VisualShaderNodeGlobalExpression VisualShaderNodeGroupBase VisualShaderNodeIf VisualShaderNodeInput
VisualShaderNodeIntConstant VisualShaderNodeIntFunc VisualShaderNodeIntOp VisualShaderNodeIntParameter
VisualShaderNodeIs VisualShaderNodeLinearSceneDepth VisualShaderNodeMix VisualShaderNodeMultiplyAdd
VisualShaderNodeOuterProduct VisualShaderNodeOutput VisualShaderNodeParameter
VisualShaderNodeParameterRef VisualShaderNodeParticleAccelerator VisualShaderNodeParticleBoxEmitter
VisualShaderNodeParticleConeVelocity VisualShaderNodeParticleEmit VisualShaderNodeParticleEmitter
VisualShaderNodeParticleMeshEmitter VisualShaderNodeParticleMultiplyByAxisAngle
VisualShaderNodeParticleOutput VisualShaderNodeParticleRandomness VisualShaderNodeParticleRingEmitter
VisualShaderNodeParticleSphereEmitter VisualShaderNodeProximityFade VisualShaderNodeRandomRange
VisualShaderNodeRemap VisualShaderNodeReroute VisualShaderNodeResizableBase
VisualShaderNodeRotationByAxis VisualShaderNodeSample3D VisualShaderNodeScreenNormalWorldSpace
VisualShaderNodeScreenUVToSdf VisualShaderNodeSdfRaymarch VisualShaderNodeSdfToScreenUV
VisualShaderNodeSmoothStep VisualShaderNodeStep VisualShaderNodeSwitch VisualShaderNodeTexture
VisualShaderNodeTexture2DArray VisualShaderNodeTexture2DArrayParameter VisualShaderNodeTexture2DParameter
VisualShaderNodeTexture3D VisualShaderNodeTexture3DParameter VisualShaderNodeTextureParameter
VisualShaderNodeTextureParameterTriplanar VisualShaderNodeTextureSdf
VisualShaderNodeTextureSdfNormal VisualShaderNodeTransformCompose VisualShaderNodeTransformConstant
VisualShaderNodeTransformDecompose VisualShaderNodeTransformFunc VisualShaderNodeTransformOp
VisualShaderNodeTransformParameter VisualShaderNodeTransformVecMult VisualShaderNodeUIntConstant
VisualShaderNodeUIntFunc VisualShaderNodeUIntOp VisualShaderNodeUIntParameter VisualShaderNodeUVFunc
VisualShaderNodeUVPolarCoord VisualShaderNodeVarying VisualShaderNodeVaryingGetter
VisualShaderNodeVaryingSetter VisualShaderNodeVec2Constant VisualShaderNodeVec2Parameter
VisualShaderNodeVec3Constant VisualShaderNodeVec3Parameter VisualShaderNodeVec4Constant
VisualShaderNodeVec4Parameter VisualShaderNodeVectorBase VisualShaderNodeVectorCompose
VisualShaderNodeVectorDecompose VisualShaderNodeVectorDistance VisualShaderNodeVectorFunc
VisualShaderNodeVectorLen VisualShaderNodeVectorOp VisualShaderNodeVectorRefract
VisualShaderNodeWorldPositionFromDepth VoxelGI VoxelGIData VScrollBar VSeparator VSlider
VSplitContainer WeakRef WebRtcDataChannel WebRtcDataChannelExtension WebRtcMultiplayerPeer
WebRtcPeerConnection WebRtcPeerConnectionExtension WebSocketMultiplayerPeer WebSocketPeer
WebXRInterface Window WorkerThreadPool WorkerThreadPoolInstance World2D World3D WorldBoundaryShape2D
WorldBoundaryShape3D WorldEnvironment X509Certificate XmlParser XRAnchor3D XRBodyModifier3D
XRBodyTracker XRCamera3D XRController3D XRControllerTracker XRFaceModifier3D XRFaceTracker
XRHandModifier3D XRHandTracker XRInterface XRInterfaceExtension XRNode3D XROrigin3D XRPose
XRPositionalTracker XRServer XRServerInstance XRTracker Xrvrs ZipPacker ZipReader""".split())

PRIM = {
    "void": "void",
    "int": "int",
    "float": "float",
    "bool": "bool",
    "String": "string",
    "StringName": "StringName",
    "NodePath": "NodePath",
    "Variant": "Variant",
    "Callable": "Callable",
    "Signal": "Signal",
    "Dictionary": "GodotDictionary",
    "Array": "GodotArray",
    "Vector2i": "Vector2I",
    "Vector3i": "Vector3I",
    "Vector4i": "Vector4I",
    "Rect2i": "Rect2I",
    "PackedByteArray": "byte[]",
    "PackedInt32Array": "int[]",
    "PackedInt64Array": "long[]",
    "PackedFloat32Array": "float[]",
    "PackedFloat64Array": "double[]",
    "PackedStringArray": "string[]",
    "PackedVector2Array": "Vector2[]",
    "PackedVector3Array": "Vector3[]",
    "PackedVector4Array": "Vector4[]",
    "PackedColorArray": "Color[]",
}

# C# 里是结构体（不能当 null 默认值）
STRUCT_TYPES = {
    "int", "float", "bool", "StringName", "Variant", "Vector2", "Vector2I", "Vector3", "Vector3I",
    "Vector4", "Vector4I", "Rect2", "Rect2I", "Color", "Transform2D", "Transform3D", "Basis",
    "Quaternion", "Plane", "Aabb", "Projection", "Callable", "Signal", "Rid",
}

CS_KEYWORDS = set("""abstract as base bool break byte case catch char checked class const continue
decimal default delegate do double else enum event explicit extern false finally fixed float for
foreach goto if implicit in int interface internal is lock long namespace new null object operator
out override params private protected public readonly ref return sbyte sealed short sizeof
stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort
using virtual void volatile while""".split())

GODOT_VIRTUALS = {
    "_ready", "_process", "_physics_process", "_enter_tree", "_exit_tree", "_input",
    "_unhandled_input", "_unhandled_key_input", "_shortcut_input", "_gui_input", "_draw",
    "_notification", "_get_configuration_warnings", "_to_string", "_can_process",
}

# GDScript 回调名 → C# 引擎虚函数名（命名必须改，否则引擎不会调用）
VIRTUAL_RENAME = {
    "_ready": "_Ready",
    "_process": "_Process",
    "_physics_process": "_PhysicsProcess",
    "_enter_tree": "_EnterTree",
    "_exit_tree": "_ExitTree",
    "_input": "_Input",
    "_unhandled_input": "_UnhandledInput",
    "_unhandled_key_input": "_UnhandledKeyInput",
    "_shortcut_input": "_ShortcutInput",
    "_gui_input": "_GuiInput",
    "_draw": "_Draw",
    "_notification": "_Notification",
    "_get_configuration_warnings": "_GetConfigurationWarnings",
    "_can_process": "_CanProcess",
    "_to_string": "_ToString",
}

DOUBLE_DELTA = {"_process", "_physics_process"}

CANVAS_VIRTUALS = {"_draw", "_gui_input"}

NODE_ROOTS = {"Node", "Node2D", "Node3D", "CanvasItem", "Control", "Sprite2D", "Sprite3D",
              "CanvasLayer", "AnimationPlayer", "Timer", "Label", "TextureRect", "SubViewport"}

GODOT_CTOR_MAP = {
    "Vector2i": "Vector2I", "Vector3i": "Vector3I", "Vector4i": "Vector4I", "Rect2i": "Rect2I",
}
GODOT_STATICS = {
    "ZERO": "Zero", "ONE": "One", "INF": "Inf", "NAN": "NaN", "LEFT": "Left", "RIGHT": "Right",
    "UP": "Up", "DOWN": "Down", "WHITE": "White", "BLACK": "Black", "TRANSPARENT": "Transparent",
}


def ident(name):
    return "@" + name if name in CS_KEYWORDS else name


def xml_escape(text):
    return text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")


def scan(s, in_triple):
    """返回 (括号净增量, 结束时是否仍在三引号字符串里)。"""
    depth = 0
    i = 0
    n = len(s)
    triple = in_triple
    while i < n:
        if triple:
            j = s.find('"""', i)
            if j < 0:
                return depth, True
            triple = False
            i = j + 3
            continue
        c = s[i]
        if c == "#":
            break
        if c == '"':
            if s.startswith('"""', i):
                triple = True
                i += 3
                continue
            i += 1
            while i < n:
                if s[i] == "\\":
                    i += 2
                    continue
                if s[i] == '"':
                    i += 1
                    break
                i += 1
            continue
        if c == "'":
            i += 1
            while i < n:
                if s[i] == "\\":
                    i += 2
                    continue
                if s[i] == "'":
                    i += 1
                    break
                i += 1
            continue
        if c in "([{":
            depth += 1
        elif c in ")]}":
            depth -= 1
        i += 1
    return depth, triple


def strip_comments(text):
    """逐行砍掉 `#` 注释（字符串 / 三引号块内的不动）。"""
    out = []
    triple = False
    for line in text.split("\n"):
        buf = []
        i = 0
        n = len(line)
        while i < n:
            if triple:
                j = line.find('"""', i)
                if j < 0:
                    buf.append(line[i:])
                    i = n
                    break
                buf.append(line[i:j + 3])
                triple = False
                i = j + 3
                continue
            c = line[i]
            if c == "#":
                break
            if c == '"':
                if line.startswith('"""', i):
                    triple = True
                    buf.append('"""')
                    i += 3
                    continue
                j = i + 1
                while j < n:
                    if line[j] == "\\":
                        j += 2
                        continue
                    if line[j] == '"':
                        j += 1
                        break
                    j += 1
                buf.append(line[i:j])
                i = j
                continue
            buf.append(c)
            i += 1
        out.append("".join(buf).rstrip())
    return "\n".join(out)


def lex(path):
    """把文件切成「逻辑行」：(-1, '', 行号) 空行 / (indent, 文本, 行号)。"""
    with open(path, encoding="utf-8") as f:
        raw = f.read()
    lines = raw.split("\n")
    out = []
    i = 0
    n = len(lines)
    while i < n:
        line = lines[i].rstrip("\r")
        stripped = line.strip()
        if stripped == "":
            out.append((-1, "", i + 1))
            i += 1
            continue
        indent = len(line) - len(line.lstrip("\t"))
        if stripped.startswith("#"):
            out.append((indent, stripped, i + 1))
            i += 1
            continue
        buf = stripped
        start = i + 1
        depth, triple = scan(buf, False)
        i += 1
        while (depth > 0 or triple or buf.rstrip().endswith("\\")) and i < n:
            nxt = lines[i].rstrip("\r")
            buf += "\n" + nxt.strip()
            d2, triple = scan(nxt, triple)
            depth += d2
            i += 1
        out.append((indent, buf, start))
    return out


def split_top(text, sep=","):
    parts = []
    buf = []
    depth = 0
    i = 0
    n = len(text)
    while i < n:
        c = text[i]
        if c == '"':
            buf.append(c)
            i += 1
            while i < n:
                buf.append(text[i])
                if text[i] == "\\":
                    i += 1
                    if i < n:
                        buf.append(text[i])
                    i += 1
                    continue
                if text[i] == '"':
                    i += 1
                    break
                i += 1
            continue
        if c in "([{":
            depth += 1
        elif c in ")]}":
            depth -= 1
        if c == sep and depth == 0:
            parts.append("".join(buf))
            buf = []
            i += 1
            continue
        buf.append(c)
        i += 1
    tail = "".join(buf)
    if tail.strip():
        parts.append(tail)
    return parts


def find_top(text, needle):
    depth = 0
    i = 0
    n = len(text)
    while i < n:
        c = text[i]
        if c == '"':
            i += 1
            while i < n:
                if text[i] == "\\":
                    i += 2
                    continue
                if text[i] == '"':
                    i += 1
                    break
                i += 1
            continue
        if c in "([{":
            depth += 1
        elif c in ")]}":
            depth -= 1
        elif depth == 0 and text.startswith(needle, i):
            return i
        i += 1
    return -1


class TypeMap:
    def __init__(self, batch_classes, repo_classes):
        self.known = set(GODOT_TYPES) | set(PRIM) | set(batch_classes) | set(repo_classes)
        self.unknown = {}

    def cs(self, gd_type, cls=None):
        """返回 (C# 类型, 是否拿不准)。cls 给上下文，用于解析类内嵌枚举 / 内嵌类。"""
        t = gd_type.strip()
        if not t:
            return "Variant", True
        if t.startswith("Array[") and t.endswith("]"):
            inner, bad = self.cs(t[6:-1], cls)
            if cls is not None and inner in cls.inner_classes:
                return "System.Collections.Generic.List<%s>" % inner, bad
            return "Godot.Collections.Array<%s>" % inner, bad
        if t in PRIM:
            return PRIM[t], False
        if "." not in t and cls is not None and t in cls.local_types:
            return t, False
        if "." in t:
            head = t.split(".")[0]
            if head in self.known:
                return t, False
        if t in self.known:
            return t, False
        self.unknown[t] = self.unknown.get(t, 0) + 1
        return "Variant", True


# ---------------------------------------------------------------- 表达式翻译

TOKEN_RE = re.compile(
    r"""\s*(?:
        (?P<num>\d+\.\d+(?:[eE][+-]?\d+)?|\d+(?:[eE][+-]?\d+)?)
      | (?P<str>"(?:[^"\\]|\\.)*")
      | (?P<name>[A-Za-z_][A-Za-z0-9_]*)
      | (?P<op><<|>>|[-+*/%|&^~(),\[\]{}.:])
    )""",
    re.X,
)


class ExprError(Exception):
    pass


def tokenize(text):
    tokens = []
    i = 0
    n = len(text)
    while i < n:
        if text[i].isspace():
            i += 1
            continue
        m = TOKEN_RE.match(text, i)
        if not m:
            raise ExprError("无法识别的记号：%r" % text[i:])
        tokens.append((m.lastgroup, m.group(m.lastgroup)))
        i = m.end()
    return tokens


class ExprParser:
    def __init__(self, text):
        self.toks = tokenize(text)
        self.pos = 0

    def peek(self):
        return self.toks[self.pos] if self.pos < len(self.toks) else (None, None)

    def take(self, value=None):
        kind, val = self.peek()
        if value is not None and val != value:
            raise ExprError("期望 %r，实际 %r" % (value, val))
        self.pos += 1
        return kind, val

    def parse(self):
        node = self.bitor()
        if self.pos != len(self.toks):
            raise ExprError("多余内容：%r" % (self.toks[self.pos:],))
        return node

    def bitor(self):
        node = self.bitxor()
        while self.peek()[1] == "|":
            self.take()
            node = ("bin", "|", node, self.bitxor())
        return node

    def bitxor(self):
        node = self.bitand()
        while self.peek()[1] == "^":
            self.take()
            node = ("bin", "^", node, self.bitand())
        return node

    def bitand(self):
        node = self.shift()
        while self.peek()[1] == "&":
            self.take()
            node = ("bin", "&", node, self.shift())
        return node

    def shift(self):
        node = self.add()
        while self.peek()[1] in ("<<", ">>"):
            op = self.take()[1]
            node = ("bin", op, node, self.add())
        return node

    def add(self):
        node = self.mul()
        while self.peek()[1] in ("+", "-"):
            op = self.take()[1]
            node = ("bin", op, node, self.mul())
        return node

    def mul(self):
        node = self.unary()
        while self.peek()[1] in ("*", "/", "%"):
            op = self.take()[1]
            node = ("bin", op, node, self.unary())
        return node

    def unary(self):
        if self.peek()[1] in ("-", "+", "~"):
            op = self.take()[1]
            return ("un", op, self.unary())
        return self.primary()

    def primary(self):
        kind, val = self.peek()
        if kind == "num":
            self.take()
            return ("num", val)
        if kind == "str":
            self.take()
            return ("str", val)
        if val == "&":
            self.take()
            k2, v2 = self.take()
            if k2 != "str":
                raise ExprError("& 后不是字符串")
            return ("strname", v2)
        if val == "(":
            self.take()
            node = self.bitor()
            self.take(")")
            return node
        if val == "[":
            self.take()
            items = []
            while self.peek()[1] != "]":
                items.append(self.bitor())
                if self.peek()[1] == ",":
                    self.take()
                elif self.peek()[1] != "]":
                    raise ExprError("数组里少了逗号")
            self.take("]")
            return ("arr", items)
        if val == "{":
            self.take()
            pairs = []
            while self.peek()[1] != "}":
                key = self.bitor()
                self.take(":")
                pairs.append((key, self.bitor()))
                if self.peek()[1] == ",":
                    self.take()
                elif self.peek()[1] != "}":
                    raise ExprError("字典里少了逗号")
            self.take("}")
            return ("dict", pairs)
        if kind == "name":
            self.take()
            name = val
            while self.peek()[1] == ".":
                self.take()
                k2, v2 = self.take()
                if k2 != "name":
                    raise ExprError("点号后不是名字")
                name += "." + v2
            if self.peek()[1] == "(":
                self.take()
                args = []
                while self.peek()[1] != ")":
                    args.append(self.bitor())
                    if self.peek()[1] == ",":
                        self.take()
                    elif self.peek()[1] != ")":
                        raise ExprError("调用参数里少了逗号")
                self.take(")")
                return ("call", name, args)
            return ("name", name)
        raise ExprError("看不懂的记号：%r" % (val,))


CTOR_TYPES = {
    "Vector2", "Vector2i", "Vector3", "Vector3i", "Vector4", "Vector4i", "Rect2", "Rect2i", "Color",
    "Transform2D", "Transform3D", "Basis", "Quaternion", "Plane", "Aabb", "Projection", "NodePath",
    "StringName", "Callable",
}

PACKED_ARRAY_ELEM = {
    "PackedByteArray": "byte",
    "PackedInt32Array": "int",
    "PackedInt64Array": "long",
    "PackedFloat32Array": "float",
    "PackedFloat64Array": "double",
    "PackedStringArray": "string",
    "PackedVector2Array": "Vector2",
    "PackedVector3Array": "Vector3",
    "PackedVector4Array": "Vector4",
    "PackedColorArray": "Color",
}
CTOR_TYPES |= set(PACKED_ARRAY_ELEM)


def cs_ctor_name(name):
    return GODOT_CTOR_MAP.get(name, name)


def vwrap(expr):
    """包成 Variant；负数 / 取反要再包一层括号（`(Variant)-1` 是语法错）。"""
    if expr[:1] in ("-", "+", "~"):
        return "(Variant)(%s)" % expr
    return "(Variant)" + expr


def emit_expr(node, tmap, ctx):
    kind = node[0]
    if kind == "num":
        text = node[1]
        if "." in text or "e" in text or "E" in text:
            return text + "f"
        return text
    if kind == "str":
        return node[1]
    if kind == "strname":
        return node[1]
    if kind == "name":
        name = node[1]
        if name in ("true", "false"):
            return name
        if name == "null":
            return "default" if ctx == "variant" else "null"
        if name == "NAN":
            return "float.NaN"
        if name == "INF":
            return "float.PositiveInfinity"
        head, _, tail = name.partition(".")
        if head in GODOT_CTOR_MAP:
            head = GODOT_CTOR_MAP[head]
        if tail and tail.isupper() and head in ("Vector2", "Vector3", "Vector4", "Rect2", "Color",
                                                "Transform2D", "Quaternion", "Basis", "Vector2I",
                                                "Vector3I", "Vector4I", "Rect2I"):
            return "%s.%s" % (head, GODOT_STATICS.get(tail, tail.title()))
        return name
    if kind == "un":
        op = node[1]
        inner = emit_expr(node[2], tmap, ctx)
        if op == "+":
            return inner
        return "%s%s" % (op, inner)
    if kind == "bin":
        left = emit_expr(node[2], tmap, ctx)
        right = emit_expr(node[3], tmap, ctx)
        return "(%s %s %s)" % (left, node[1], right)
    if kind == "call":
        fname = node[1]
        args = node[2]
        if fname == "Callable" and not args:
            return "default"
        if fname in ("float", "int", "bool") and len(args) == 1:
            return "((%s)%s)" % (fname, emit_expr(args[0], tmap, "variant"))
        if fname in ("String", "str") and len(args) == 1:
            return "((string)%s)" % emit_expr(args[0], tmap, "variant")
        if fname in PACKED_ARRAY_ELEM:
            inner = ", ".join(emit_expr(a, tmap, "variant") for a in args)
            return "new %s[] { %s }" % (PACKED_ARRAY_ELEM[fname], inner)
        if fname in CTOR_TYPES:
            head = cs_ctor_name(fname)
            inner = ", ".join(emit_expr(a, tmap, "variant") for a in args)
            return "new %s(%s)" % (head, inner)
        raise ExprError("不支持的构造调用：%s" % fname)
    if kind == "arr":
        elements = node[1]
        if ctx.startswith("elem:"):
            elem = ctx[5:]
            items = ", ".join(emit_value(it, tmap, elem) for it in elements)
            return "new Godot.Collections.Array<%s> { %s }" % (elem, items)
        items = ", ".join(vwrap(emit_expr(it, tmap, "variant")) for it in elements)
        return "new GodotArray { %s }" % items
    if kind == "dict":
        pairs = []
        for k, v in node[1]:
            ks = emit_expr(k, tmap, "variant")
            vs = emit_expr(v, tmap, "variant")
            pairs.append("{ %s, %s }" % (vwrap(ks), vwrap(vs)))
        return "new GodotDictionary { %s }" % ", ".join(pairs)
    raise ExprError("未知语法树节点：%r" % (kind,))


def emit_value(node, tmap, target):
    if target == "variant":
        return vwrap(emit_expr(node, tmap, "variant"))
    if target in ("string", "StringName"):
        if node[0] in ("str", "strname"):
            return node[1]
        if node[0] == "name" and node[1] == "null":
            return "null"
        if node[0] == "name":
            return node[1]
        raise ExprError("字符串位置不是字符串字面量")
    if target in ("int", "float", "bool"):
        return emit_expr(node, tmap, "variant")
    if target == "GodotDictionary":
        return emit_expr(node, tmap, "dict")
    if target == "GodotArray":
        return emit_expr(node, tmap, "array")
    if target.startswith("Godot.Collections.Array<"):
        return emit_expr(node, tmap, "elem:" + target[len("Godot.Collections.Array<"):-1])
    if target.startswith("System.Collections.Generic.List<"):
        elem = target[len("System.Collections.Generic.List<"):-1]
        items = ", ".join(emit_value(it, tmap, elem) for it in node[1]) if node[0] == "arr" else ""
        return "new System.Collections.Generic.List<%s> { %s }" % (elem, items)
    if node[0] == "name" and node[1] == "null":
        return "null"
    return emit_expr(node, tmap, "variant")


def infer_type(node):
    kind = node[0]
    if kind == "num":
        return "float" if ("." in node[1] or "e" in node[1]) else "int"
    if kind == "str":
        return "String"
    if kind == "strname":
        return "StringName"
    if kind == "name":
        if node[1] in ("true", "false"):
            return "bool"
        return None
    if kind == "arr":
        return "Array"
    if kind == "dict":
        return "Dictionary"
    if kind == "un" and node[1] == "-":
        return infer_type(node[2])
    if kind == "call":
        head = node[1]
        if head == "Callable":
            return "Callable"
        if head in CTOR_TYPES:
            return head
    return None

CLASS_CONST_TYPES = {}
CLASSES_BY_NAME = {}


def prepass(classes, tmap):
    """先把所有类的常量/变量类型过三遍，供跨类引用（PlantDef.ROLE_IDLE 之类）反查。"""
    for _ in range(3):
        for c in classes:
            for m in c.members:
                if m.kind not in ("const", "var"):
                    continue
                vt = (m.value_text or "").strip()
                node = None
                if vt and not vt.startswith('"""'):
                    try:
                        node = ExprParser(vt).parse()
                    except ExprError:
                        node = None
                if m.type_text:
                    t, bad = tmap.cs(m.type_text, c)
                    if bad:
                        continue
                else:
                    if vt.startswith('"""'):
                        t = "string"
                    else:
                        t = cs_infer(node, c, tmap)
                        if t is None:
                            continue
                        if m.kind == "var":
                            eh = enum_head(node, c)
                            if eh and t == "int":
                                t = eh
                c.const_syms[m.name] = t
                CLASS_CONST_TYPES[(c.name, m.name)] = t


ARITH_OPS = set("+-*/%")
INT_OPS = set(["&", "|", "^", "<<", ">>"])


def cs_infer(node, cls, tmap):
    """按 C# 目标类型推断表达式类型；推断不出返回 None。"""
    if node is None:
        return None
    kind = node[0]
    if kind == "name":
        n = node[1]
        if n in ("true", "false"):
            return "bool"
        if n == "null":
            return None
        if n in ("NAN", "INF"):
            return "float"
        if "." in n:
            head, member = n.split(".", 1)
            if (head, member) in CLASS_CONST_TYPES:
                return CLASS_CONST_TYPES[(head, member)]
            if head in ALL_ENUM_NAMES:
                return "int"
            if head in GODOT_TYPES and member.isupper():
                t, bad = tmap.cs(head, cls)
                return None if bad else t
            return None
        c = cls
        hops = 0
        while c is not None and hops < 30:
            if n in getattr(c, "const_syms", {}):
                return c.const_syms[n]
            c = CLASSES_BY_NAME.get(getattr(c, "base", ""))
            hops += 1
        return None
    if kind == "bin":
        op = node[1]
        left = cs_infer(node[2], cls, tmap)
        right = cs_infer(node[3], cls, tmap)
        if op in ARITH_OPS:
            if left == "string" or right == "string":
                return "string"
            if left in ("float", "double") or right in ("float", "double"):
                return "float"
            if left is not None and right is not None:
                return "int"
            return None
        if op in INT_OPS:
            return "int"
        if op in ("<", ">", "<=", ">=", "==", "!="):
            return "bool"
        return None
    if kind == "un":
        return cs_infer(node[2], cls, tmap)
    if kind == "call":
        head = node[1]
        if head.endswith(".new") and not node[2]:
            t, bad = tmap.cs(head[:-4], cls)
            return None if bad else t
        if head in ("float", "int", "bool", "String", "str") and len(node[2]) == 1:
            return {"float": "float", "int": "int", "bool": "bool",
                    "String": "string", "str": "string"}[head]
    src = infer_type(node)
    if src is None:
        return None
    t, bad = tmap.cs(src, cls)
    return None if bad else t


def enum_head(node, cls):
    """若表达式完全由同一个枚举的成员组成，返回该枚举名；否则 None。"""
    if node is None:
        return None
    kind = node[0]
    if kind == "name":
        n = node[1]
        if "." in n:
            head, member = n.split(".", 1)
            if head in ALL_ENUM_NAMES and member.isupper():
                return head
        return None
    if kind == "bin":
        a = enum_head(node[2], cls)
        b = enum_head(node[3], cls)
        if a and b and a == b:
            return a
        return None
    if kind == "un":
        return enum_head(node[2], cls)
    return None


def has_enum_leaf(node, cls):
    if node is None:
        return False
    kind = node[0]
    if kind == "name":
        n = node[1]
        if "." in n:
            return n.split(".")[0] in ALL_ENUM_NAMES
        return False
    if kind == "bin":
        return has_enum_leaf(node[2], cls) or has_enum_leaf(node[3], cls)
    if kind == "un":
        return has_enum_leaf(node[2], cls)
    if kind == "call":
        return any(has_enum_leaf(a, cls) for a in node[2])
    return False


def resolve_member_type(member, node, cls, tmap, is_var=False):
    """返回 (cs_type, bad)。顺带把常量/变量的类型登记进 cls.const_syms 供后续引用推断。"""
    if member.type_text:
        cs_type, bad = tmap.cs(member.type_text, cls)
        if not bad:
            cls.const_syms[member.name] = cs_type
        return cs_type, bad
    t = cs_infer(node, cls, tmap)
    if t is None:
        return "Variant", True
    if is_var:
        eh = enum_head(node, cls)
        if eh and t == "int":
            t = eh
    cls.const_syms[member.name] = t
    return t, False


# ---------------------------------------------------------------- 声明解析


class Member:
    def __init__(self, kind, **kw):
        self.kind = kind
        self.__dict__.update(kw)
        self.virtual = False
        self.override = False
        self.doc = []


ALL_ENUM_NAMES = set()


class CsClass:
    def __init__(self, name, base, path):
        self.name = name
        self.inner_classes = set()
        self.base = base
        self.path = path
        self.doc = []
        self.members = []
        self.inner = []
        self.regions_ok = True
        self.local_types = set()
        self.const_syms = {}


RE_CLASS_NAME = re.compile(r"^class_name\s+(\w+)\s*$")
RE_EXTENDS = re.compile(r"^extends\s+([\w\.]+)\s*$")
RE_SIGNAL = re.compile(r"^signal\s+(\w+)\s*(?:\((.*)\))?\s*$", re.S)
RE_CLASS_INNER = re.compile(r"^class\s+(\w+)\s*:\s*$")
RE_DOC = re.compile(r"^##\s?(.*)$")


def parse_params(text, tmap, cls):
    params = []
    for raw in split_top(text):
        p = raw.strip()
        if not p:
            continue
        eq = find_top(p, "=")
        if eq >= 0:
            left = p[:eq].strip()
            default_text = p[eq + 1:].strip()
        else:
            left = p
            default_text = None
        if left.endswith(":"):
            left = left[:-1].rstrip()
        colon = find_top(left, ":")
        if colon >= 0:
            name = left[:colon].strip()
            type_text = left[colon + 1:].strip()
        else:
            name = left.strip()
            type_text = None
        params.append({"name": name, "type": type_text, "default": default_text})
    return params


def parse_func(text):
    m = re.match(r"^(static\s+)?func\s+(\w+)\s*\(", text)
    if not m:
        return None
    i = m.end() - 1
    depth = 0
    j = i
    n = len(text)
    while j < n:
        c = text[j]
        if c == '"':
            j += 1
            while j < n:
                if text[j] == "\\":
                    j += 2
                    continue
                if text[j] == '"':
                    break
                j += 1
        elif c == "(":
            depth += 1
        elif c == ")":
            depth -= 1
            if depth == 0:
                break
        j += 1
    params_text = text[i + 1:j]
    rest = text[j + 1:].strip()
    ret = None
    if rest.startswith("->"):
        ret = rest[2:]
        cut = ret.find(":")
        if cut >= 0:
            ret = ret[:cut]
        ret = ret.strip()
    return m.group(1) is not None, m.group(2), params_text, ret


def parse_var_like(text, keyword):
    m = re.match(r"^(static\s+)?%s\s+(\w+)(.*)$" % keyword, text, re.S)
    if not m:
        return None
    is_static = bool(m.group(1))
    name = m.group(2)
    rest = m.group(3).strip()
    type_text = None
    value_text = None
    if rest.startswith(":="):
        value_text = rest[2:].strip()
    elif rest.startswith("="):
        value_text = rest[1:].strip()
    elif rest.startswith(":"):
        rest2 = rest[1:].strip()
        eq = find_top(rest2, "=")
        if eq >= 0:
            type_text = rest2[:eq].strip()
            value_text = rest2[eq + 1:].strip()
        else:
            type_text = rest2.strip()
    elif rest == "":
        pass
    else:
        return None
    if type_text is not None and type_text == "":
        type_text = None
    return is_static, name, type_text, value_text


def parse_enum(text):
    m = re.match(r"^enum\s+(\w+)\s*\{(.*)\}\s*$", text, re.S)
    if not m:
        return None
    name = m.group(1)
    body = m.group(2)
    raw_items = []
    buf = []
    depth = 0
    i = 0
    n = len(body)
    while i < n:
        c = body[i]
        if c == '"':
            buf.append(c)
            i += 1
            while i < n:
                buf.append(body[i])
                if body[i] == "\\":
                    i += 1
                    if i < n:
                        buf.append(body[i])
                    i += 1
                    continue
                if body[i] == '"':
                    i += 1
                    break
                i += 1
            continue
        if c in "([{":
            depth += 1
        elif c in ")]}":
            depth -= 1
        if c == "," and depth == 0:
            raw_items.append("".join(buf))
            buf = []
            i += 1
            continue
        buf.append(c)
        i += 1
    if "".join(buf).strip():
        raw_items.append("".join(buf))
    items = []
    for raw in raw_items:
        doc = ""
        doc_at = find_top(raw, "##")
        if doc_at >= 0:
            doc = raw[doc_at + 2:].strip()
            raw = raw[:doc_at]
        raw = raw.strip()
        if not raw:
            continue
        eq = find_top(raw, "=")
        if eq >= 0:
            items.append((raw[:eq].strip(), raw[eq + 1:].strip(), doc))
        else:
            items.append((raw, None, doc))
    return name, items


def parse_top_member(text, no, tmap, cls):
    text = strip_comments(text).replace("\\\n", " ").strip()
    if not text:
        return None
    m = RE_SIGNAL.match(text)
    if m:
        return Member("signal", name=m.group(1), params=parse_params(m.group(2) or "", tmap, cls), no=no)
    if text.startswith("enum "):
        parsed = parse_enum(_keep_enum_comments(text))
        if parsed:
            name, items = parsed
            return Member("enum", name=name,
                          items=[{"name": a, "value": b, "doc": c} for a, b, c in items], no=no)
        return None
    if text.startswith("const "):
        parsed = parse_var_like(text, "const")
        if parsed:
            _, name, type_text, value_text = parsed
            return Member("const", name=name, type_text=type_text, value_text=value_text, no=no)
        return None
    if text.startswith("var ") or text.startswith("static var "):
        parsed = parse_var_like(text, "var")
        if parsed:
            is_static, name, type_text, value_text = parsed
            return Member("var", name=name, type_text=type_text, value_text=value_text,
                          is_static=is_static, no=no)
        return None
    if re.match(r"^static\s+func\s+", text) or re.match(r"^func\s+", text):
        parsed = parse_func(text)
        if parsed:
            is_static, name, params_text, ret = parsed
            return Member("func", name=name, is_static=is_static,
                          params=parse_params(params_text, tmap, cls), ret=ret, no=no,
                          is_init=(name == "_init"))
        return None
    return None


def _keep_enum_comments(text):
    """enum 的 `##` 成员注释要留着（只砍整行 `#` 注释之外的行内注释在 parse_enum 里处理）。"""
    return text


def parse_file(path, rel, tmap):
    cls = CsClass("", "", rel)
    members = []
    inner = None
    inner_members = []
    inner_doc = []
    pending_doc = []
    region_depth = 0
    expect_class_doc = False
    class_doc = []
    entries = lex(path)
    for indent, text, no in entries:
        if indent < 0:
            pending_doc = []
            expect_class_doc = False
            continue
        if text.startswith("#region"):
            region_depth += 1
            target = members if inner is None else inner_members
            target.append(Member("region", text=text[len("#region"):].strip(), no=no))
            continue
        if text.startswith("#endregion"):
            region_depth -= 1
            if region_depth < 0:
                cls.regions_ok = False
            target = members if inner is None else inner_members
            target.append(Member("endregion", no=no))
            continue
        if text.startswith("##"):
            if indent == 0 and inner is None and expect_class_doc:
                m = RE_DOC.match(text)
                class_doc.append(m.group(1) if m else "")
            elif indent <= (1 if inner is not None else 0):
                m = RE_DOC.match(text)
                content = m.group(1) if m else ""
                if inner is not None and indent == 0:
                    inner_doc.append(content)
                else:
                    pending_doc.append(content)
            continue
        if text.startswith("#"):
            continue

        if inner is not None and indent == 0:
            cls.inner.append((inner, inner_members, inner_doc))
            inner = None
            inner_members = []
            inner_doc = []

        if indent == 0:
            m = RE_CLASS_NAME.match(text)
            if m:
                cls.name = m.group(1)
                expect_class_doc = True
                pending_doc = []
                continue
            m = RE_EXTENDS.match(text)
            if m:
                cls.base = m.group(1)
                expect_class_doc = True
                pending_doc = []
                continue
            m = RE_CLASS_INNER.match(text)
            if m:
                inner = m.group(1)
                inner_members = []
                inner_doc = []
                pending_doc = []
                continue
            expect_class_doc = False
            member = parse_top_member(text, no, tmap, cls)
            if member is not None:
                member.doc = pending_doc
                members.append(member)
                if member.kind == "enum" and inner is None:
                    cls.local_types.add(member.name)
                    ALL_ENUM_NAMES.add(member.name)
            pending_doc = []
            continue
        if inner is not None and indent == 1:
            member = parse_top_member(text, no, tmap, cls)
            if member is not None:
                member.doc = pending_doc
                inner_members.append(member)
            pending_doc = []
            continue
        pending_doc = []
    if inner is not None:
        cls.inner.append((inner, inner_members, inner_doc))
    if region_depth != 0:
        cls.regions_ok = False
    cls.members = members
    cls.doc = class_doc
    for name, _, _ in cls.inner:
        cls.local_types.add(name)
        cls.inner_classes.add(name)
    # 同文件里 `const B := A` 这种，按 A 的显式类型补 B 的类型
    declared = {}
    for m in members:
        if m.kind in ("const", "var") and getattr(m, "type_text", None):
            declared[m.name] = m.type_text
    for m in members:
        if m.kind in ("const", "var") and not getattr(m, "type_text", None):
            value = (getattr(m, "value_text", "") or "").strip()
            if re.match(r"^[A-Za-z_]\w*$", value) and value in declared:
                m.type_text = declared[value]
    return cls


# ---------------------------------------------------------------- 输出


def emit_doc(lines, indent, extra=None):
    out = []
    body = list(lines)
    if extra:
        body = body + [""] + extra
    if not body:
        return out
    pad = "\t" * indent
    out.append(pad + "/// <summary>")
    for line in body:
        out.append((pad + "/// " + xml_escape(line)).rstrip())
    out.append(pad + "/// </summary>")
    return out


def is_ref_type(cs_type):
    return cs_type not in STRUCT_TYPES


def translate_default(text, cs_type, tmap, errors, where, cls):
    text = text.strip()
    if cs_type in ("int", "float", "bool"):
        try:
            return emit_expr(ExprParser(text).parse(), tmap, "variant")
        except ExprError:
            errors.append("%s 默认值无法转换（%s=%s）" % (where, cs_type, text))
            return "default"
    if cs_type == "string":
        try:
            node = ExprParser(text).parse()
        except ExprError:
            return "null"
        if node[0] in ("str", "strname"):
            return node[1]
        if node[0] == "name" and node[1] == "null":
            return "null"
        return "null"
    if cs_type == "Variant":
        return "default"
    try:
        node = ExprParser(text).parse()
    except ExprError:
        node = None
    is_enum = (cs_type in cls.local_types or cs_type.split(".")[-1] in cls.local_types
               or ("." in cs_type and cs_type.split(".")[-1] in ALL_ENUM_NAMES))
    if is_enum:
        if node is not None and node[0] == "name":
            return node[1]
        return "default"
    if node is not None and node[0] == "name" and node[1] == "null":
        return "null" if is_ref_type(cs_type) else "default"
    return "null" if is_ref_type(cs_type) else "default"


def pretty_value(text, ind):
    """把单行的集合初始化器折成多行（只动顶层元素，子容器递归）。"""
    idx = text.find("{")
    if idx < 0:
        return text
    depth = 0
    end = -1
    i = idx
    n = len(text)
    while i < n:
        c = text[i]
        if c == '"':
            i += 1
            while i < n:
                if text[i] == "\\":
                    i += 2
                    continue
                if text[i] == '"':
                    break
                i += 1
        elif c == "{":
            depth += 1
        elif c == "}":
            depth -= 1
            if depth == 0:
                end = i
                break
        i += 1
    if end < 0:
        return text
    head = text[:idx].rstrip()
    inner = text[idx + 1:end]
    tail = text[end + 1:].strip()
    items = [it.strip() for it in split_top(inner) if it.strip()]
    if not items:
        return text
    open_pad = "\t" * ind
    item_pad = "\t" * (ind + 1)
    parts = []
    for it in items:
        if it.startswith("new ") and "{" in it:
            it = pretty_value(it, ind + 1)
        parts.append(item_pad + it)
    body = ",\n".join(parts)
    suffix = (" " + tail) if tail else ""
    return head + "\n" + open_pad + "{\n" + body + ",\n" + open_pad + "}" + suffix


def emit_member(member, cls, tmap, errors, indent=1):
    pad = "\t" * indent
    out = []
    kind = member.kind
    if kind == "region":
        return [pad + "#region " + member.text] if getattr(member, "text", "") else [pad + "#region"]
    if kind == "endregion":
        return [pad + "#endregion"]
    out.extend(emit_doc(member.doc, indent))
    if kind == "signal":
        params = []
        for p in member.params:
            ct, bad = tmap.cs(p["type"] or "Variant", cls)
            if bad:
                out.append(pad + "// 待核对：信号参数 %s 的类型拿不准，暂用 Variant" % p["name"])
            params.append("%s %s" % (ct, ident(p["name"])))
        out.append(pad + "[Signal]")
        out.append(pad + "public delegate void %sEventHandler(%s);" % (member.name, ", ".join(params)))
        return out
    if kind == "enum":
        out.append(pad + "public enum " + member.name)
        out.append(pad + "{")
        for item in member.items:
            if item["doc"]:
                out.append((pad + "\t/// " + xml_escape(item["doc"])).rstrip())
            if item["value"] is not None:
                try:
                    val = emit_expr(ExprParser(item["value"]).parse(), tmap, "variant")
                except ExprError:
                    val = None
                    errors.append("%s:%s 枚举值无法转换（%s.%s）" %
                                  (cls.path, member.no, member.name, item["name"]))
                out.append(pad + "\t%s%s," % (item["name"], "" if val is None else " = " + val))
            else:
                out.append(pad + "\t%s," % item["name"])
        out.append(pad + "}")
        return out
    if kind == "const":
        type_text = member.type_text
        value_text = (member.value_text or "").strip()
        node = None
        if value_text.startswith('"""'):
            pass
        else:
            try:
                node = ExprParser(value_text).parse()
            except ExprError:
                node = None
        if value_text.startswith('"""'):
            cs_type, bad = "string", False
        else:
            cs_type, bad = resolve_member_type(member, node, cls, tmap)
        if bad:
            out.append(pad + "// 待核对：%s 的类型拿不准，暂用 Variant" % member.name)
        is_const_able = cs_type in ("int", "float", "bool", "string")
        value = None
        if value_text.startswith('"""'):
            inner = value_text[3:]
            if inner.endswith('"""'):
                inner = inner[:-3]
            value = '@"' + inner.replace('"', '""') + '"'
            cs_type = "string"
            is_const_able = True
        elif node is not None:
            try:
                value = emit_value(node, tmap, "variant" if cs_type == "Variant" else cs_type)
            except ExprError:
                value = None
        if value is None:
            value = "default"
            errors.append("%s:%s 常量值无法转换（%s）" % (cls.path, member.no, member.name))
        if cs_type == "int" and node is not None and has_enum_leaf(node, cls):
            value = "(int)(%s)" % value
        kw = "const" if is_const_able else "static readonly"
        if "{" in value and len(value) > 100:
            value = pretty_value(value, indent)
        out.append(pad + "public %s %s %s = %s;" % (kw, cs_type, ident(member.name), value))
        return out
    if kind == "var":
        type_text = member.type_text
        value_text = member.value_text
        node = None
        if value_text:
            try:
                node = ExprParser(value_text).parse()
            except ExprError:
                node = None
        cs_type, bad = resolve_member_type(member, node, cls, tmap, is_var=True)
        if bad:
            out.append(pad + "// 待核对：%s 的类型拿不准，暂用 Variant" % member.name)
        value = None
        if node is not None and cs_type != "Variant":
            try:
                value = emit_value(node, tmap, cs_type)
            except ExprError:
                value = None
            if value is not None and cs_type == "int" and has_enum_leaf(node, cls):
                value = "(int)(%s)" % value
        prefix = "private" if member.name.startswith("_") else "public"
        if member.is_static:
            prefix += " static"
        decl = pad + "%s %s %s" % (prefix, cs_type, ident(member.name))
        if value is not None:
            if "{" in value and len(value) > 100:
                value = pretty_value(value, indent)
            decl += " = " + value
        out.append(decl + ";")
        return out
    if kind == "func":
        where = "%s:%s %s" % (cls.path, member.no, member.name)
        if member.is_init:
            params = []
            for p in member.params:
                ct, bad = tmap.cs(p["type"] or "Variant", cls)
                item = "%s %s" % (ct, ident(p["name"]))
                if p["default"] is not None:
                    item += " = " + translate_default(p["default"], ct, tmap, errors, where, cls)
                params.append(item)
            out.append(pad + "public %s(%s)" % (cls.name, ", ".join(params)))
            out.append(pad + "{")
            out.append(pad + '\tthrow new NotImplementedException("TODO 移植 %s:%s");' % (cls.path, member.no))
            out.append(pad + "}")
            return out
        ret_type, ret_bad = tmap.cs(member.ret or "void", cls)
        if ret_bad:
            out.append(pad + "// 待核对：返回类型拿不准，暂用 Variant")
        params = []
        for index, p in enumerate(member.params):
            ct, bad = tmap.cs(p["type"] or "Variant", cls)
            if member.name in DOUBLE_DELTA and index == 0:
                ct = "double"
                bad = False
            if bad:
                out.append(pad + "// 待核对：参数 %s 的类型拿不准，暂用 Variant" % p["name"])
            item = "%s %s" % (ct, ident(p["name"]))
            if p["default"] is not None:
                item += " = " + translate_default(p["default"], ct, tmap, errors, where, cls)
            params.append(item)
        mods = []
        if member.is_static:
            mods.append("static")
        elif member.override:
            mods.append("override")
        elif member.virtual:
            mods.append("virtual")
        mods.insert(0, "public")
        method_name = VIRTUAL_RENAME.get(member.name, member.name)
        out.append(pad + " ".join(mods) + " " + ret_type + " " + ident(method_name) + "(" +
                   ", ".join(params) + ")")
        out.append(pad + "{")
        out.append(pad + '\tthrow new NotImplementedException("TODO 移植 %s:%s");' % (cls.path, member.no))
        out.append(pad + "}")
        return out
    raise ExprError("未知成员类型 %s" % kind)


def chain_of(cls, by_name):
    bases = []
    base = cls.base
    seen = set()
    while base in by_name and base not in seen:
        seen.add(base)
        bases.append(base)
        base = by_name[base].base
    return bases, base


def apply_virtuals(classes):
    by_name = {c.name: c for c in classes}
    sigs = {}
    for c in classes:
        d = {}
        for m in c.members:
            if m.kind != "func" or m.is_init or m.is_static:
                continue
            key = (m.name, tuple((p["type"] or "Variant") for p in m.params))
            d.setdefault(key, m)
        sigs[c.name] = d
    for c in classes:
        bases, root = chain_of(c, by_name)
        # 本类 + 祖先的枚举 / 内嵌类，供类型解析用
        local = set(c.local_types)
        for b in bases:
            local |= by_name[b].local_types
        c.local_types = local
        chain_is_node = root in NODE_ROOTS
        chain_is_canvas = root in NODE_ROOTS and root not in ("Node",)
        for m in c.members:
            if m.kind != "func" or m.is_init or m.is_static:
                continue
            if m.name in GODOT_VIRTUALS:
                if m.name in CANVAS_VIRTUALS:
                    m.override = chain_is_canvas
                elif m.name == "_notification":
                    m.override = True
                else:
                    m.override = chain_is_node
                continue
            for b in bases:
                key = (m.name, tuple((p["type"] or "Variant") for p in m.params))
                if key in sigs.get(b, {}):
                    m.override = True
                    sigs[b][key].virtual = True
                    break


ERRORS = []


def load_repo_classes():
    names = set()
    for dirpath, _, files in os.walk(os.path.join(DST_ROOT, "src")):
        for f in files:
            if f.endswith(".cs"):
                names.add(os.path.splitext(f)[0])
    return names


def collect_files():
    out = []
    for d in SCOPE:
        base = os.path.join(SRC_ROOT, d)
        for dirpath, _, files in os.walk(base):
            for f in sorted(files):
                if f.endswith(".gd"):
                    full = os.path.join(dirpath, f)
                    out.append((full, os.path.relpath(full, SRC_ROOT).replace("\\", "/")))
    return sorted(out, key=lambda x: x[1])


def build():
    files = collect_files()
    tmap = TypeMap(set(), load_repo_classes())
    classes = []
    for full, rel in files:
        classes.append(parse_file(full, rel, tmap))
    tmap.known |= {c.name for c in classes}
    CLASSES_BY_NAME.update({c.name: c for c in classes})
    apply_virtuals(classes)
    prepass(classes, tmap)
    return classes, tmap, files


def render(classes, tmap):
    out = []
    for c in classes:
        lines = []
        for m in c.members:
            if lines:
                lines.append("")
            lines.extend(emit_member(m, c, tmap, ERRORS))
        for inner_name, inner_members, inner_doc in c.inner:
            lines.append("")
            lines.extend(emit_doc(inner_doc, 1))
            lines.append("\tpublic class " + inner_name)
            lines.append("\t{")
            for m in inner_members:
                lines.extend(emit_member(m, c, tmap, ERRORS, indent=2))
            lines.append("\t}")
        out.append((c, lines))
    return out


def main():
    mode = sys.argv[1] if len(sys.argv) > 1 else "--survey"
    classes, tmap, files = build()
    rendered = render(classes, tmap)

    if mode == "--survey":
        total = {"signal": 0, "enum": 0, "const": 0, "var": 0, "func": 0}
        for c in classes:
            for m in c.members:
                if m.kind in total:
                    total[m.kind] += 1
        print("文件数：%d 声明：%s" % (len(files), total))
        print("拿不准的类型：")
        for k, v in sorted(tmap.unknown.items(), key=lambda x: -x[1]):
            print("  %s x%d" % (k, v))
        print("转换失败（%d）：" % len(ERRORS))
        for e in ERRORS:
            print("  " + e)

    if mode == "--write":
        for c, lines in rendered:
            dst = os.path.join(DST_ROOT, c.path[:-3] + ".cs")
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            head = ["using Godot;",
                    "using GodotArray = Godot.Collections.Array;",
                    "using GodotDictionary = Godot.Collections.Dictionary;",
                    "using System;",
                    "",
                    "namespace Pvz;",
                    ""]
            body = []
            body.extend(emit_doc(c.doc, 0, ["移植自 `%s`（`extends %s`）；签名由 C0 契约波次冻结，"
                                            "实现层只改函数体。" % (c.path, c.base)]))
            body.append("public partial class %s : %s" % (c.name, c.base))
            body.append("{")
            body.extend(lines)
            body.append("}")
            with open(dst, "w", encoding="utf-8", newline="\n") as f:
                f.write("\n".join(head + body) + "\n")
        print("已写出 %d 个 .cs；值转换失败 %d 处（已用 default）" % (len(rendered), len(ERRORS)))

    if mode == "--check":
        bad = 0
        for c, lines in rendered:
            dst = os.path.join(DST_ROOT, c.path[:-3] + ".cs")
            if not os.path.exists(dst):
                print("缺文件：%s" % c.path)
                bad += 1
                continue
            with open(dst, encoding="utf-8") as f:
                text = f.read()
            if ("class %s : %s" % (c.name, c.base)) not in text:
                print("%s 继承链不对：期望 %s : %s" % (c.path, c.name, c.base))
                bad += 1
            for m in c.members:
                if m.kind == "signal" and ("%sEventHandler" % m.name) not in text:
                    print("%s 缺信号 %s" % (c.path, m.name))
                    bad += 1
                if m.kind == "func":
                    want = VIRTUAL_RENAME.get(m.name, m.name)
                    if m.name == "_init":
                        want = c.name
                    if ("%s(" % want) not in text:
                        print("%s 缺方法 %s（C# 名 %s）" % (c.path, m.name, want))
                        bad += 1
        print("对账问题数：%d" % bad)


if __name__ == "__main__":
    main()
