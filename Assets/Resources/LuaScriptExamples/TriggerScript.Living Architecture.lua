Settings = {
    description="Grow a ribbed pavilion inside each guide."
}

-- Grow a twisted pavilion inside each guide. Try a sphere, box or capsule.
-- Ribs run between points on the lower and upper surfaces of the guide.
Parameters = {
    ribs = { label = "Ribs", type = "int", min = 4, max = 48, default = 16 },
    twist = { label = "Twist", type = "int", min = -150, max = 150, default = 65 },
    waist = { label = "Pinch", type = "float", min = 0, max = 1, default = 0.3 },
    ink = { label = "Ink", type = "color", default = Color:New(0.95, 0.8, 0.53) },
    width = { label = "Line width", type = "float", min = 0.01, max = 0.5, default = 0.06 }
}

local function build(guide)
    local bottom, top = {}, {}
    local twist = math.rad(Parameters.twist)
    local centre = (guide:SurfacePoint(Vector3.up) + guide:SurfacePoint(Vector3.down)) / 2
    for i = 1, Parameters.ribs do
        local a = 2 * math.pi * i / Parameters.ribs
        bottom[i] = guide:SurfacePoint(Vector3:New(math.cos(a), -1, math.sin(a)))
        top[i] = guide:SurfacePoint(Vector3:New(math.cos(a + twist), 1, math.sin(a + twist)))
    end
    local index = 0
    Timer:Set(function()
        index = index + 1
        local points = {}
        for j = 0, 16 do
            local t = j / 16
            local p = Vector3:Lerp(bottom[index], top[index], t)
            points[j + 1] = Vector3:Lerp(p, centre, Parameters.waist * 4 * t * (1 - t))
        end
        Path:New(points):DrawPreview("Ink", Parameters.width, Parameters.ink)
        if index == Parameters.ribs then
            for _, ring in ipairs({bottom, top}) do
                table.insert(ring, ring[1])
                local path = Path:New(ring)
                path:SubdivideSegments(4)
                path:DrawPreview("Ink", Parameters.width, Parameters.ink)
            end
        end
    end, 0.08, 0, Parameters.ribs)
end

function OnTrigger()
    local guides = Sketch.guides
    if guides.count == 0 then print("Place a guide to grow a pavilion inside it.") end
    for i = 0, guides.count - 1 do build(guides[i]) end
end
