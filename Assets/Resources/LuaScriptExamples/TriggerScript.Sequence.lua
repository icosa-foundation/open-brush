Settings = {
    description="Step through selected layers one by one or build them up."
}

-- Choose panels, illustrations or speech bubbles in the Layers picker.
-- Leave the selection empty to use all layers without triggers.
-- Turn on Build up for a comic page. Use a second trigger with Reverse to step back.
Parameters = {
    panels = { label = "Panels", type = "layer", allowMultiple = true },
    accumulate = { label = "Build up", type = "toggle", default = false },
    reverse = { label = "Reverse", type = "toggle", default = false },
    loop = { label = "Loop", type = "toggle", default = true }
}

function OnTrigger()
    local auto = Parameters.panels.count == 0
    local layers = auto and Sketch.layers or Parameters.panels
    local panels, current, shown = {}, 0, 0
    for i = 0, layers.count - 1 do
        local layer = layers[i]
        if not auto or not layer.hasTriggers then
            table.insert(panels, layer)
            if layer.visible then
                current = #panels
                shown = shown + 1
            end
        end
    end
    if #panels == 0 then
        print("Choose layers for the sequence.")
        return
    end

    -- Read the sketch itself so separate forward and back triggers stay in sync.
    local nextPanel
    if shown == 0 or (not Parameters.accumulate and shown > 1) then
        nextPanel = Parameters.reverse and #panels or 1
    else
        nextPanel = current + (Parameters.reverse and -1 or 1)
        if nextPanel < 1 or nextPanel > #panels then
            if not Parameters.loop then return end
            nextPanel = Parameters.reverse and #panels or 1
        end
    end

    for i, layer in ipairs(panels) do
        local show = i == nextPanel or (Parameters.accumulate and i < nextPanel)
        if show and not layer.visible then layer:Show() end
        if not show and layer.visible then layer:Hide() end
    end
end
