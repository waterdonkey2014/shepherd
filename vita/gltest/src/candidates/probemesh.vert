#version 100
precision highp float;
attribute vec4 a_pos;
attribute vec4 a_color;
attribute vec4 a_uv;
uniform vec4 u_xform;
varying vec4 v_color;
varying vec2 v_uv;
void main()
{
    v_color = a_color;
    v_uv = a_uv.xy;
    vec2 ndc = a_pos.xy * u_xform.xy + u_xform.zw;
    gl_Position = vec4(ndc, 0.0, 1.0);
}
