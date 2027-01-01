Generated minimal static-import regression fixtures (Open Brush, Apache-2.0).
Each triangle has an expected Unity world size of 0.5 x 1 x 0 metres.
STL uses millimetres/Z-up, including an ASCII file and VisCAM red facet colour.
3DS has a master scale of 2 and a textured Phong material (shininess 30).
Its input vertices span 1 x 0 x 2; Assimp applies inverse master scale and Z-up
conversion. tex.png is a 1 x 1 RGBA texture to exercise small image handling.
