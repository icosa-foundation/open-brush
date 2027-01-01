Settings = {
    description="Spread layers apart. Activate again to reassemble them."
}

-- Separate a sculpture into parts, then tap again to reassemble it.
-- Leave Parts empty to use all visible layers without triggers.
Parameters = {
    parts = { label = "Parts", type = "layer", allowMultiple = true },
    distance = { label = "Spacing", type = "float", min = 0.1, max = 20, default = 3 },
    stack = { label = "Stack vertically", type = "toggle", default = false },
    seconds = { label = "Seconds", type = "float", min = 0.1, max = 3, default = 0.8 }
}

function OnTrigger()
    local auto = Parameters.parts.count == 0
    local layers = auto and Sketch.layers or Parameters.parts
    local parts, centre = {}, Vector3.zero
    local separated = false
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if layer.visible and (not auto or not layer.hasTriggers) then
            if layer.moving then return end
            local home = layer.startCenter
            table.insert(parts, { layer = layer, home = home })
            centre = centre + home
            if (layer.center - home).magnitude > 0.001 then separated = true end
        end
    end
    if #parts < 2 then
        print("Choose at least two visible layers to separate.")
        return
    end

    centre = centre / #parts
    for i, part in ipairs(parts) do
        local target = part.home
        if not separated then
            local direction = part.home - centre
            if Parameters.stack then
                direction = Vector3.up * (i - (#parts + 1) / 2)
            elseif direction.magnitude < 0.001 then
                -- Concentric artwork fans out in the drawing plane.
                local angle = 2 * math.pi * (i - 1) / #parts
                direction = Vector3:New(math.cos(angle), math.sin(angle), 0)
            else
                direction = direction.normalized
            end
            target = target + direction * Parameters.distance
        end
        part.layer:AnimateTo(target, part.layer.rotation, Parameters.seconds)
    end
end
