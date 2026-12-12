// Composes the face renders of CameraProjection into one output image: fisheye dome (Dome 180 / 210, Dome Warp),
// equirectangular, cylinder, or the room's walls side by side (Room). Drawn as a full-screen triangle
// (DrawProcedural, 3 vertices) into the output texture. With _TestPattern 1 it draws the mode's test card instead.
//
// Passes:
//   0  composite (full-screen triangle): the output, or the test card. Standard and Room show _CardTex, the card
//      drawn once by passes 1 to 3; the other modes draw their direction grid here, with _Glyph* labels.
//   1  test card background (full-screen triangle, into the card texture): grid, circles, colour bars, borders
//   2  test card text (mesh in output uv: label boxes and glyphs of the font texture)
//   3  test card logo (mesh in output uv)
//
// Faces, in the rig's frame (x right, y up, z forward), same table as CameraProjection.cs:
// 0 front (+Z, up +Y), 1 right (+X, up +Y), 2 back (-Z, up +Y), 3 left (-X, up +Y), 4 up (+Y, up -Z), 5 down (-Y, up +Z).
// Room walls use the same indices (4 = ceiling, 5 = floor); each wall's texture is its whole image (off-axis frustum).
// Keep the direction math in sync with CameraProjection.Direction / UV (face selection and label placement).
Shader "Hidden/Oxipital/CameraProjection"
{
    HLSLINCLUDE
    #pragma target 4.5
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

    TEXTURE2D(_Face0);
    TEXTURE2D(_Face1);
    TEXTURE2D(_Face2);
    TEXTURE2D(_Face3);
    TEXTURE2D(_Face4);
    TEXTURE2D(_Face5);
    TEXTURE2D(_WarpTex);        // Dome Warp: the single camera's render
    TEXTURE2D(_FontTex);        // test pattern text: the built-in font's dynamic texture (alpha)
    TEXTURE2D(_CardTex);        // Standard and Room test card
    TEXTURE2D(_LogoTex);        // logo of the test card
    SAMPLER(sampler_LinearClamp);

    int _Mode;                  // CameraProjection.ProjectionMode
    int _TestPattern;           // 1: draw the test card
    float _Aperture;            // dome aperture (rad)
    float _Tilt;                // dome tilt (rad): 0 = zenith up, PI/2 = looking forward
    float _Rotation;            // spin of the dome image / yaw of equirectangular and cylinder (rad)
    float _CylinderAngle;       // horizontal angle of the cylinder (rad)
    float _CylinderHalfHeight;  // tan(vertical fov / 2)
    float _FaceUVScale;         // tan(45 deg) / tan(face fov / 2): the faces overlap a little
    float _OutputAspect;        // width / height
    float4 _OutputSize;         // width, height in pixels
    float _WarpHeight;          // Dome Warp: the camera's distance below the dome's base, in dome radii
    float4 _RoomCell[6];        // Room: each wall's rectangle in the output (uv x0, y0, x1, y1); empty = off
    float4 _RoomSize;           // Room: width, height, depth (m)
    int _CardMode;              // test card: 0 Standard, 1 Room
    float _CardCell;            // test card: side of a grid square in pixels
    float _CardMajor;           // test card: squares between two major (blue) lines

    #define MAX_GLYPHS 192
    #define MAX_BOXES 24
    int _GlyphCount;
    float4 _GlyphRect[MAX_GLYPHS];  // output uv x0, y0, x1, y1
    float4 _GlyphUV0[MAX_GLYPHS];   // font uv bottom left (xy), bottom right (zw)
    float4 _GlyphUV1[MAX_GLYPHS];   // font uv top left (xy)
    float4 _GlyphColor[MAX_GLYPHS];
    int _BoxCount;
    float4 _BoxRect[MAX_BOXES];     // dark boxes behind the labels

    static const int MODE_STANDARD = 0;
    static const int MODE_DOME180 = 1;
    static const int MODE_DOME210 = 2;
    static const int MODE_EQUIRECTANGULAR = 3;
    static const int MODE_CYLINDER = 4;
    static const int MODE_ROOM = 5;
    static const int MODE_DOMEWARP = 6;

    // Same colours as CameraProjection.s_wallColors: front, right, back, left, ceiling (up), floor (down)
    static const float3 WALL_COLORS[6] =
    {
        float3(1.0, 0.35, 0.3), float3(0.4, 1.0, 0.4), float3(0.45, 0.6, 1.0),
        float3(1.0, 0.9, 0.3), float3(0.4, 1.0, 1.0), float3(1.0, 0.5, 1.0)
    };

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

    // ---- Test pattern helpers ----

    // Coverage of a line of widthPx pixels at distance distPx
    float Line(float distPx, float widthPx)
    {
        return saturate(widthPx * 0.5 + 0.5 - abs(distPx));
    }

    // Coverage of the lines of a regular grid: value f crosses a line at each integer; fw = its change per pixel
    float GridLine(float f, float fw, float widthPx)
    {
        return Line(abs(frac(f + 0.5) - 0.5) / max(fw, 1e-6), widthPx);
    }

    float3 Over(float3 c, float3 lineColor, float coverage)
    {
        return lerp(c, lineColor, coverage);
    }
    ENDHLSL

    SubShader
    {
        // 0: composite
        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            float4 SampleTexture(int face, float2 uv)
            {
                float4 color;
                [branch] if (face == 0) color = SAMPLE_TEXTURE2D_LOD(_Face0, sampler_LinearClamp, uv, 0);
                else if (face == 1) color = SAMPLE_TEXTURE2D_LOD(_Face1, sampler_LinearClamp, uv, 0);
                else if (face == 2) color = SAMPLE_TEXTURE2D_LOD(_Face2, sampler_LinearClamp, uv, 0);
                else if (face == 3) color = SAMPLE_TEXTURE2D_LOD(_Face3, sampler_LinearClamp, uv, 0);
                else if (face == 4) color = SAMPLE_TEXTURE2D_LOD(_Face4, sampler_LinearClamp, uv, 0);
                else color = SAMPLE_TEXTURE2D_LOD(_Face5, sampler_LinearClamp, uv, 0);
                // Opaque output: HDRP leaves the camera's alpha at 0 or arbitrary, and the output is shown through UI
                // (Spout Preview RawImage) or sent over Spout, where that alpha made the image see-through (washed grey)
                return float4(color.rgb, 1);
            }

            float4 SampleFace(int face, float2 uv)
            {
                return SampleTexture(face, (uv - 0.5) * _FaceUVScale + 0.5);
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

            // Labels: dark boxes, then the glyphs
            float3 DrawText(float3 c, float2 uv)
            {
                for (int b = 0; b < _BoxCount; b++)
                {
                    float4 r = _BoxRect[b];
                    if (all(uv >= r.xy) && all(uv <= r.zw))
                        c *= 0.2;
                }
                for (int g = 0; g < _GlyphCount; g++)
                {
                    float4 r = _GlyphRect[g];
                    if (any(uv < r.xy) || any(uv > r.zw))
                        continue;
                    float2 t = (uv - r.xy) / (r.zw - r.xy);
                    float2 fontUV = _GlyphUV0[g].xy + (_GlyphUV0[g].zw - _GlyphUV0[g].xy) * t.x + (_GlyphUV1[g].xy - _GlyphUV0[g].xy) * t.y;
                    float a = SAMPLE_TEXTURE2D_LOD(_FontTex, sampler_LinearClamp, fontUV, 0).a;
                    c = lerp(c, _GlyphColor[g].rgb, smoothstep(0.25, 0.6, a));
                }
                return c;
            }

            // Domes, equirectangular, cylinder: azimuth / elevation grid of the scene direction d (rig frame)
            float3 DirectionPattern(float3 d)
            {
                float elevation = degrees(asin(clamp(d.y / length(d), -1.0, 1.0)));
                float azimuth = degrees(atan2(d.x, d.z));            // 0 = front, 90 = right
                float shifted = degrees(atan2(-d.x, -d.z));          // same, its seam at the front
                float azimuthWidth = min(fwidth(azimuth), fwidth(shifted));
                float elevationWidth = fwidth(elevation);

                // Quadrant tint: front red, right green, back blue, left yellow; below the horizon darker
                int quadrant = (int)floor(fmod(azimuth + 405.0, 360.0) / 90.0);
                float3 c = WALL_COLORS[quadrant] * (elevation >= 0 ? 0.12 : 0.04);

                // Elevation rings every 10 degrees, the horizon thick
                c = Over(c, 0.45, GridLine(elevation / 10.0, elevationWidth / 10.0, 1.2));
                c = Over(c, 1.0, Line(elevation / max(elevationWidth, 1e-6), 4.0));
                // Spokes every 10 degrees (thin), 30 (bright); faded near the poles where they crowd
                float poleFade = saturate((88.0 - abs(elevation)) / 6.0);
                c = Over(c, 0.25, GridLine(azimuth / 10.0, azimuthWidth / 10.0, 1.0) * poleFade * saturate((80.0 - abs(elevation)) / 6.0));
                c = Over(c, 0.6, GridLine(azimuth / 30.0, azimuthWidth / 30.0, 1.5) * poleFade);
                // Front, right, back, left spokes thick in their colour
                float cardinal = abs(frac(azimuth / 90.0 + 0.5) - 0.5) * 90.0 / max(azimuthWidth, 1e-6);
                int side = (int)floor(fmod(azimuth + 405.0, 360.0) / 90.0);
                c = Over(c, WALL_COLORS[side], Line(cardinal, 5.0) * poleFade);
                return c;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.uv;
                bool pattern = _TestPattern == 1;

                if (_Mode == MODE_STANDARD)
                {
                    // Only drawn with the test pattern (CameraProjection.OnEndCameraRendering), over the camera's image
                    return float4(SAMPLE_TEXTURE2D_LOD(_CardTex, sampler_LinearClamp, uv, 0).rgb, 1);
                }

                if (_Mode == MODE_ROOM)
                {
                    if (pattern)
                        return float4(SAMPLE_TEXTURE2D_LOD(_CardTex, sampler_LinearClamp, uv, 0).rgb, 1);
                    for (int w = 0; w < 6; w++)
                    {
                        float4 cell = _RoomCell[w];
                        if (cell.z <= cell.x || any(uv < cell.xy) || any(uv > cell.zw))
                            continue;
                        return SampleTexture(w, (uv - cell.xy) / (cell.zw - cell.xy));
                    }
                    return float4(0, 0, 0, 1);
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
                    // Edge circle of the test card: 3 pixels inside the dome's rim
                    float pixelsPerUnit = min(_OutputSize.x, _OutputSize.y) * 0.5;
                    if (r > 1.0)
                        return pattern ? float4(DrawText(0, uv), 1) : float4(0, 0, 0, 1);

                    float theta = r * _Aperture * 0.5;
                    float phi = atan2(p.y, p.x) + _Rotation;
                    float s = sin(theta);
                    d = float3(s * cos(phi), s * sin(phi), cos(theta)); // looking forward, image up = up

                    if (_Mode == MODE_DOMEWARP && !pattern)
                    {
                        // Dome of radius 1, base in the plane z = 0, the camera at (0, 0, -_WarpHeight) looking along
                        // +z with the base square (-1..1) as its frame (CameraProjection sets the camera to the tilted
                        // dome's axis, so the tilt is in the camera). The point d of the dome shows the pixel where the
                        // line from the camera to it crosses the base.
                        float k = _WarpHeight / (d.z + _WarpHeight);
                        float2 q = d.xy * k;
                        return float4(SAMPLE_TEXTURE2D_LOD(_WarpTex, sampler_LinearClamp, q * 0.5 + 0.5, 0).rgb, 1);
                    }

                    // Tilt: at 0 the centre goes to the zenith and the bottom of the image to the front
                    float b = HALF_PI - _Tilt;
                    float cb = cos(b);
                    float sb = sin(b);
                    d = float3(d.x, d.y * cb + d.z * sb, -d.y * sb + d.z * cb);

                    if (pattern)
                    {
                        float3 c = DirectionPattern(d);
                        c = Over(c, 1.0, Line((1.0 - r) * pixelsPerUnit - 1.5, 3.0));
                        return float4(DrawText(c, uv), 1);
                    }
                }

                if (pattern)
                    return float4(DrawText(DirectionPattern(d), uv), 1);
                return SampleDirection(d);
            }
            ENDHLSL
        }

        // 1: test card background
        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            // Colour bars (white, yellow, cyan, green, magenta, red, blue, black) in rect (local uv x0, y0, x1, y1)
            // of a region of sizePx pixels, in a dark grey frame
            float3 Bars(float3 c, float2 local, float2 sizePx, float4 rect)
            {
                float frame = max(3.0, sizePx.y * 0.006);
                float2 px = local * sizePx;
                float4 r = rect * sizePx.xyxy;
                if (all(px >= r.xy - frame) && all(px <= r.zw + frame))
                    c = 0.12;
                if (all(px >= r.xy) && all(px <= r.zw))
                {
                    int bar = min(7, (int)floor((px.x - r.x) / (r.z - r.x) * 8.0));
                    static const float3 colours[8] = { float3(1,1,1), float3(1,1,0), float3(0,1,1), float3(0,1,0),
                                                       float3(1,0,1), float3(1,0,0), float3(0,0,1), float3(0,0,0) };
                    c = colours[bar];
                }
                return c;
            }

            // Standard (after Gamgie's 16:9 test card): square grid from the centre in thin red lines, blue every _CardMajor squares, thick red every two majors and through the centre; a circle of
            // the image's height in the middle and one on each side, tangent to it; colour bars; green border.
            float3 StandardCard(float2 uv)
            {
                float2 size = _OutputSize.xy;
                float2 px = uv * size;
                float2 fromCentre = px - size * 0.5;
                float cell = _CardCell;
                float2 f = fromCentre / cell;
                float3 c = 0;

                c = Over(c, float3(0.85, 0, 0), max(GridLine(f.x, 1.0 / cell, 1.0), GridLine(f.y, 1.0 / cell, 1.0)));
                float2 g = f / _CardMajor;
                float gw = 1.0 / (cell * _CardMajor);
                c = Over(c, float3(0, 0, 0.9), max(GridLine(g.x, gw, 1.5), GridLine(g.y, gw, 1.5)));
                c = Over(c, float3(1, 0, 0), max(GridLine(g.x * 0.5, gw * 0.5, 2.5), GridLine(g.y * 0.5, gw * 0.5, 2.5)));
                c = Over(c, float3(1, 0, 0), max(Line(fromCentre.x, 4.0), Line(fromCentre.y, 4.0)));

                float radius = size.y * 0.5;
                c = Over(c, 1.0, Line(length(fromCentre) - radius, 2.0));
                c = Over(c, 1.0, Line(length(fromCentre - float2(size.y, 0)) - radius, 1.2));
                c = Over(c, 1.0, Line(length(fromCentre + float2(size.y, 0)) - radius, 1.2));

                c = Bars(c, uv, size, float4(0.165, 0.265, 0.835, 0.415));

                float2 pixel = floor(px);
                if (pixel.x < 2 || pixel.y < 2 || pixel.x >= size.x - 2 || pixel.y >= size.y - 2)
                    c = float3(0, 1, 0);
                return c;
            }

            // Room: one card per wall, its grid from the wall's centre, in the wall's colour
            float3 RoomCard(float2 uv)
            {
                for (int w = 0; w < 6; w++)
                {
                    float4 cell = _RoomCell[w];
                    if (cell.z <= cell.x || any(uv < cell.xy) || any(uv > cell.zw))
                        continue;
                    float2 local = (uv - cell.xy) / (cell.zw - cell.xy);
                    float2 sizePx = (cell.zw - cell.xy) * _OutputSize.xy;
                    float2 p = local * sizePx;
                    float2 fromCentre = p - sizePx * 0.5;
                    float3 colour = WALL_COLORS[w];
                    float3 c = colour * 0.06;

                    float2 f = fromCentre / _CardCell;
                    c = Over(c, colour * 0.35, max(GridLine(f.x, 1.0 / _CardCell, 1.0), GridLine(f.y, 1.0 / _CardCell, 1.0)));
                    float2 g = f / _CardMajor;
                    float gw = 1.0 / (_CardCell * _CardMajor);
                    c = Over(c, colour * 0.9, max(GridLine(g.x, gw, 2.0), GridLine(g.y, gw, 2.0)));
                    c = Over(c, 1.0, max(Line(fromCentre.x, 3.0), Line(fromCentre.y, 3.0)));
                    // Diagonals and a circle
                    float diagonal = length(sizePx);
                    c = Over(c, colour * 0.7, Line((p.x * sizePx.y - p.y * sizePx.x) / diagonal, 1.5));
                    c = Over(c, colour * 0.7, Line((p.x * sizePx.y - (sizePx.y - p.y) * sizePx.x) / diagonal, 1.5));
                    c = Over(c, 1.0, Line(length(fromCentre) - min(sizePx.x, sizePx.y) * 0.45, 2.0));

                    c = Bars(c, local, sizePx, float4(0.2, 0.3, 0.8, 0.42));

                    // Border: 5 pixels of the wall's colour, white on the outermost pixel
                    float2 edge = min(p, sizePx - p);
                    float e = min(edge.x, edge.y);
                    if (e < 5.0) c = colour;
                    if (e < 1.0) c = 1.0;
                    return c;
                }
                return 0;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                return float4(_CardMode == 1 ? RoomCard(i.uv) : StandardCard(i.uv), 1);
            }
            ENDHLSL
        }

        // 2: test card text, 3: logo. Meshes whose positions are output uv (0..1)
        HLSLINCLUDE
        struct MeshAttributes
        {
            float3 positionOS : POSITION;
            float4 color : COLOR;
            float2 uv : TEXCOORD0;
        };

        struct MeshVaryings
        {
            float4 positionCS : SV_POSITION;
            float4 color : COLOR;
            float2 uv : TEXCOORD0;
        };

        MeshVaryings MeshVert(MeshAttributes v)
        {
            MeshVaryings o;
            float2 p = v.positionOS.xy * 2.0 - 1.0;
            #if UNITY_UV_STARTS_AT_TOP
            p.y = -p.y; // same orientation as the full-screen triangle's uv (GetFullScreenTriangleTexCoord)
            #endif
            o.positionCS = float4(p, 0.5, 1.0);
            o.color = v.color;
            o.uv = v.uv;
            return o;
        }
        ENDHLSL

        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex MeshVert
            #pragma fragment Frag

            float4 Frag(MeshVaryings i) : SV_Target
            {
                // uv < 0: a plain quad (the dark box behind a label)
                float a = i.uv.x < 0 ? 1.0 : SAMPLE_TEXTURE2D_LOD(_FontTex, sampler_LinearClamp, i.uv, 0).a;
                return float4(i.color.rgb, i.color.a * a);
            }
            ENDHLSL
        }

        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex MeshVert
            #pragma fragment Frag

            float4 Frag(MeshVaryings i) : SV_Target
            {
                // White on transparent, or white on black (alpha from the brightness)
                float4 t = SAMPLE_TEXTURE2D(_LogoTex, sampler_LinearClamp, i.uv);
                float a = t.a * max(t.r, max(t.g, t.b));
                return float4(i.color.rgb, i.color.a * a);
            }
            ENDHLSL
        }
    }
}
