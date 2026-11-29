// Shepherd GL backend, kit 14.2 (Render/K142Gpu.cs, SHEPHERD_K142_MODGRAB): the multiply blend (BLENDMODE_MOD: dst x src, the
// destination's alpha kept) done by a program over the draw's box instead of by the blend unit. u_tex = the draw's own output over
// white (no blend; white where it drew nothing), u_grab = the frame under the draw (copied just before), both the target's size and
// top-down layout, sampled at texel centres (nearest). Drawn with no blend. Prelude precision: highp (GlBackend.FragPrecision).
uniform sampler2D u_tex;
uniform sampler2D u_grab;
varying vec2 v_uv;
void main()
{
    vec4 s = texture2D(u_tex, v_uv);
    vec4 b = texture2D(u_grab, v_uv);
    gl_FragColor = vec4(s.rgb * b.rgb, b.a);
}
