// Composes the six face renders of CameraProjection into one output image: fisheye dome (Dome 180 / 210),
// equirectangular, cylinder, or the six faces side by side (Room). Drawn as a full-screen triangle
// (DrawProcedural, 3 vertices) into the output texture.
//
// Faces, in the rig's frame (x right, y up, z forward), same table as CameraProjection.cs:
// 0 front (+Z, up +Y), 1 right (+X, up +Y), 2 back (-Z, up +Y), 3 left (-X, up +Y), 4 up (+Y, up -Z), 5 down (-Y, up +Z).
// Keep the direction math in sync with CameraProjection.Direction (used to know which faces to render).
Shader "Hidden/Oxipital/CameraProjection"
{
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 4.5

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            TEXTURE2D(_Face0);
            TEXTURE2D(_Face1);
            TEXTURE2D(_Face2);
            TEXTURE2D(_Face3);
            TEXTURE2D(_Face4);
            TEXTURE2D(_Face5);
            SAMPLER(sampler_LinearClamp);

            int _Mode;                  // CameraProjection.ProjectionMode
            float _Aperture;            // dome aperture (rad)
            float _Tilt;                // dome tilt (rad): 0 = zenith up, PI/2 = looking forward
            float _Rotation;            // spin of the dome image / yaw of equirectangular and cylinder (rad)
            float _CylinderAngle;       // horizontal angle of the cylinder (rad)
            float _CylinderHalfHeight;  // tan(vertical fov / 2)
            float _FaceUVScale;         // tan(45 deg) / tan(face fov / 2): the faces overlap a little
            float _OutputAspect;        // width / height

            static const int MODE_DOME180 = 1;
            static const int MODE_DOME210 = 2;
            static const int MODE_EQUIRECTANGULAR = 3;
            static const int MODE_CYLINDER = 4;
            static const int MODE_ROOM = 5;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings o;
                o.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
                o.uv = GetFullScreenTriangleTexCoord(vertexID);
                return o;
            }

            float4 SampleFace(int face, float2 uv)
            {
                uv = (uv - 0.5) * _FaceUVScale + 0.5;
                float4 color;
                [branch] if (face == 0) color = SAMPLE_TEXTURE2D_LOD(_Face0, sampler_LinearClamp, uv, 0);
                else if (face == 1) color = SAMPLE_TEXTURE2D_LOD(_Face1, sampler_LinearClamp, uv, 0);
                else if (face == 2) color = SAMPLE_TEXTURE2D_LOD(_Face2, sampler_LinearClamp, uv, 0);
                else if (face == 3) color = SAMPLE_TEXTURE2D_LOD(_Face3, sampler_LinearClamp, uv, 0);
                else if (face == 4) color = SAMPLE_TEXTURE2D_LOD(_Face4, sampler_LinearClamp, uv, 0);
                else color = SAMPLE_TEXTURE2D_LOD(_Face5, sampler_LinearClamp, uv, 0);
                return color;
            }

            // Direction (rig frame) -> face index and uv (0..1) on that face, for a 90 degree face
            float4 SampleDirection(float3 d)
            {
                float3 a = abs(d);
                int face;
                float2 uv;
                if (a.x >= a.y && a.x >= a.z)
                {
                    if (d.x > 0) { face = 1; uv = float2(-d.z, d.y) / a.x; }
                    else         { face = 3; uv = float2( d.z, d.y) / a.x; }
                }
                else if (a.y >= a.z)
                {
                    if (d.y > 0) { face = 4; uv = float2(d.x, -d.z) / a.y; }
                    else         { face = 5; uv = float2(d.x,  d.z) / a.y; }
                }
                else
                {
                    if (d.z > 0) { face = 0; uv = float2( d.x, d.y) / a.z; }
                    else         { face = 2; uv = float2(-d.x, d.y) / a.z; }
                }
                return SampleFace(face, uv * 0.5 + 0.5);
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.uv;

                if (_Mode == MODE_ROOM)
                {
                    // 3 x 2 atlas. Top row: left, front, right. Bottom row: back, down (floor), up (ceiling).
                    int column = min((int)(uv.x * 3.0), 2);
                    int row = min((int)(uv.y * 2.0), 1);
                    float2 local = frac(uv * float2(3.0, 2.0));
                    int face = row == 1 ? (column == 0 ? 3 : (column == 1 ? 0 : 1))
                                        : (column == 0 ? 2 : (column == 1 ? 5 : 4));
                    return SampleFace(face, local);
                }

                float3 d;
                if (_Mode == MODE_EQUIRECTANGULAR)
                {
                    float lon = (uv.x - 0.5) * TWO_PI + _Rotation;
                    float lat = (uv.y - 0.5) * PI;
                    d = float3(cos(lat) * sin(lon), sin(lat), cos(lat) * cos(lon));
                }
                else if (_Mode == MODE_CYLINDER)
                {
                    float lon = (uv.x - 0.5) * _CylinderAngle + _Rotation;
                    d = float3(sin(lon), (uv.y - 0.5) * 2.0 * _CylinderHalfHeight, cos(lon));
                }
                else
                {
                    // Dome: angular (equidistant) fisheye in the largest centred circle
                    float2 p = (uv - 0.5) * 2.0;
                    if (_OutputAspect > 1.0) p.x *= _OutputAspect;
                    else p.y /= _OutputAspect;
                    float r = length(p);
                    if (r > 1.0)
                        return float4(0, 0, 0, 1);

                    float theta = r * _Aperture * 0.5;
                    float phi = atan2(p.y, p.x) + _Rotation;
                    float s = sin(theta);
                    d = float3(s * cos(phi), s * sin(phi), cos(theta)); // looking forward, image up = up

                    // Tilt: at 0 the centre goes to the zenith and the bottom of the image to the front
                    float b = HALF_PI - _Tilt;
                    float cb = cos(b);
                    float sb = sin(b);
                    d = float3(d.x, d.y * cb + d.z * sb, -d.y * sb + d.z * cb);
                }

                return SampleDirection(d);
            }
            ENDHLSL
        }
    }
}
