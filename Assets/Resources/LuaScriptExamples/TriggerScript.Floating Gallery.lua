Settings = {
    description="Bring each piece forward in turn, then restore the layout."
}

-- Each touch brings the next piece to the front (-Z) and sends the rest
-- to a row behind it. One more touch restores the original composition.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    depth = { label = "Bring forward", type = "float", min = 0.1, max = 10, default = 2 },
    gap = { label = "Row spacing", type = "float", min = 0.1, max = 10, default = 2 },
    seconds = { label = "Seconds", type = "float", min = 0.1, max = 4, default = 0.8 }
}

function OnTrigger()
    local auto = Parameters.layers.count == 0
    local layers = auto and Sketch.layers or Parameters.layers
    local parts, centre = {}, Vector3.zero
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible and (not auto or not layer.hasTriggers) then
            if layer.moving then return end
            table.insert(parts, layer)
            centre = centre + layer.startCenter
        end
    end
    if #parts == 0 then return end
    centre = centre / #parts
    local nearest = centre.z
    for _, layer in ipairs(parts) do
        nearest = math.min(nearest, layer.startCenter.z)
    end
    local front = Vector3:New(centre.x, centre.y, nearest - Parameters.depth)
    local focus = 1
    for i, layer in ipairs(parts) do
        if (layer.center - front).magnitude < 0.001 then
            focus = i + 1
            break
        end
    end
    local slot = 0
    for i, layer in ipairs(parts) do
        local target = layer.startCenter
        if i == focus then
            target = front
        elseif focus <= #parts then
            slot = slot + 1
            target = centre + Vector3.right * ((slot - #parts / 2) * Parameters.gap)
        end
        layer:AnimateTo(target, layer.rotation, Parameters.seconds)
    end
end
