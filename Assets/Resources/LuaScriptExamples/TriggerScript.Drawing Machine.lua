Settings = {
    description="Draw a looping 3D pattern in front of the viewer."
}

-- Trace a three-dimensional harmonograph. Integer frequencies close the curve.
-- Set Lobes to zero to let the machine choose a new rhythm each time.
Parameters = {
    distance = { label = "Distance", type = "float", min = 1, max = 20, default = 5 },
    radius = { label = "Radius", type = "float", min = 0.1, max = 6, default = 1.5 },
    lobes = { label = "Lobes", type = "int", min = 0, max = 17, default = 0 },
    depth = { label = "Depth", type = "float", min = 0, max = 2, default = 0.4 },
    ink = { label = "Ink", type = "color", default = Color:New(1, 0.49, 0.18) },
    width = { label = "Line width", type = "float", min = 0.01, max = 0.5, default = 0.06 }
}

function OnTrigger()
    local origin = Headset.position + Headset.direction * Parameters.distance
    local right = Rotation:RotateVector(Headset.rotation, Vector3.right)
    local up = Rotation:RotateVector(Headset.rotation, Vector3.up)
    local n = Parameters.lobes
    if n == 0 then n = Random:Range(3, 16) end
    local phase = Random.value * 2 * math.pi
    local points = {}
    local samples = math.max(240, 40 * n)
    for i = 0, samples do
        local t = 2 * math.pi * i / samples
        local r = Parameters.radius * (0.68 + 0.32 * math.cos(n * t))
        local depth = Parameters.depth * math.sin((n + 1) * t + phase)
        points[i + 1] = origin + right * (r * math.cos(2 * t))
                       + up * (r * math.sin(2 * t)) + Headset.direction * depth
    end
    Path:New(points):DrawPreview("Ink", Parameters.width, Parameters.ink)
end
