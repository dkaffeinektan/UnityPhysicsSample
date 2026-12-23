// Shows a nearly flat height field: color from the height, contour lines, and lighting with exaggerated slopes.
// Everything is computed per pixel from the interpolated height and normal, so the triangles are not visible.
Shader "Eden/Infinite Floor"
{
	Properties
	{
		_LowColor("Low Color", Color) = (0.08, 0.34, 0.75, 1)
		_MiddleColor("Middle Color", Color) = (0.72, 0.74, 0.72, 1)
		_HighColor("High Color", Color) = (0.95, 0.42, 0.08, 1)
		[Tooltip(Height in meters where the low and high colors are reached)]
		_HeightRange("Height Range (m)", Float) = 0.1

		_ContourColor("Contour Color (alpha is the strength)", Color) = (0.02, 0.03, 0.04, 0.6)
		_ContourSpacing("Contour Spacing (m)", Float) = 0.005
		_ContourWidth("Contour Width (pixels)", Range(0.5, 5)) = 1.5

		_SlopeExaggeration("Slope Exaggeration (lighting only)", Float) = 150
	}

	SubShader
	{
		Tags
		{
			"RenderType" = "Opaque"
			"RenderPipeline" = "UniversalPipeline"
			"Queue" = "Geometry"
		}

		HLSLINCLUDE
		#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

		CBUFFER_START(UnityPerMaterial)
			half4 _LowColor;
			half4 _MiddleColor;
			half4 _HighColor;
			half4 _ContourColor;
			float _HeightRange;
			float _ContourSpacing;
			float _ContourWidth;
			float _SlopeExaggeration;
		CBUFFER_END

		struct Attributes
		{
			float4 positionOS : POSITION;
			float3 normalOS : NORMAL;
			UNITY_VERTEX_INPUT_INSTANCE_ID
		};

		struct Varyings
		{
			float4 positionCS : SV_POSITION;
			float3 positionWS : TEXCOORD0;
			float3 normalWS : TEXCOORD1;
			float height : TEXCOORD2;
			float fogFactor : TEXCOORD3;
			UNITY_VERTEX_INPUT_INSTANCE_ID
			UNITY_VERTEX_OUTPUT_STEREO
		};

		Varyings FloorVertex(Attributes input)
		{
			Varyings output = (Varyings)0;
			UNITY_SETUP_INSTANCE_ID(input);
			UNITY_TRANSFER_INSTANCE_ID(input, output);
			UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

			output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
			output.positionCS = TransformWorldToHClip(output.positionWS);
			output.normalWS = TransformObjectToWorldNormal(input.normalOS);
			output.height = input.positionOS.y;
			output.fogFactor = ComputeFogFactor(output.positionCS.z);
			return output;
		}
		ENDHLSL

		Pass
		{
			Name "ForwardLit"
			Tags { "LightMode" = "UniversalForward" }

			HLSLPROGRAM
			#pragma target 3.5
			#pragma vertex FloorVertex
			#pragma fragment FloorFragment
			#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
			#pragma multi_compile_fragment _ _SHADOWS_SOFT
			#pragma multi_compile_instancing
			#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
			#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

			half3 GetHeightColor(float height)
			{
				float level = clamp(height / _HeightRange, -1.0, 1.0);
				half3 extreme = level < 0.0 ? _LowColor.rgb : _HighColor.rgb;
				return lerp(_MiddleColor.rgb, extreme, abs(level));
			}

			// The screen-space derivative of the height comes from the slope: ddx(height) is constant on each triangle, and
			// would make the width of the lines jump from one triangle to the next.
			half GetContour(float height, float2 slope, float2 positionXZ)
			{
				float level = height / _ContourSpacing;
				float2 derivatives = float2(dot(slope, ddx(positionXZ)), dot(slope, ddy(positionXZ))) / _ContourSpacing;
				float levelsPerPixel = max(length(derivatives), 1e-6);
				float pixels = abs(frac(level + 0.5) - 0.5) / levelsPerPixel;
				float contour = 1.0 - smoothstep(_ContourWidth * 0.5 - 0.5, _ContourWidth * 0.5 + 0.5, pixels);

				// Lines closer than a few pixels would alias.
				return contour * (1.0 - smoothstep(0.1, 0.4, levelsPerPixel));
			}

			half4 FloorFragment(Varyings input) : SV_Target
			{
				// SampleSH reads the ambient light from the instance data.
				UNITY_SETUP_INSTANCE_ID(input);
				UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

				float2 slope = -input.normalWS.xz / input.normalWS.y;
				half contour = GetContour(input.height, slope, input.positionWS.xz) * _ContourColor.a;
				half3 albedo = lerp(GetHeightColor(input.height), _ContourColor.rgb, contour);

				float3 normal = normalize(float3(-slope.x * _SlopeExaggeration, 1.0, -slope.y * _SlopeExaggeration));
				Light light = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
				half3 diffuse = LightingLambert(light.color, light.direction, normal);
				half3 lighting = diffuse * light.shadowAttenuation * light.distanceAttenuation + SampleSH(normal);

				return half4(MixFog(albedo * lighting, input.fogFactor), 1.0);
			}
			ENDHLSL
		}

		Pass
		{
			Name "DepthOnly"
			Tags { "LightMode" = "DepthOnly" }

			ColorMask R

			HLSLPROGRAM
			#pragma target 3.5
			#pragma vertex FloorVertex
			#pragma fragment DepthFragment
			#pragma multi_compile_instancing
			#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

			half DepthFragment(Varyings input) : SV_Target
			{
				return input.positionCS.z;
			}
			ENDHLSL
		}

		Pass
		{
			Name "DepthNormals"
			Tags { "LightMode" = "DepthNormals" }

			HLSLPROGRAM
			#pragma target 3.5
			#pragma vertex FloorVertex
			#pragma fragment DepthNormalsFragment
			#pragma multi_compile_instancing
			#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

			half4 DepthNormalsFragment(Varyings input) : SV_Target
			{
				return half4(normalize(input.normalWS), 0.0);
			}
			ENDHLSL
		}
	}

	FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
