#version 100
precision highp float;
uniform sampler2D u_tex;
uniform sampler2D u_tex1;
uniform vec4 u_p0;
varying vec4 v_color;
varying vec2 v_uv;
void main()
{
    gl_FragColor = texture2D(u_tex, v_uv) * v_color * texture2D(u_tex1, v_uv) * u_p0;
}
