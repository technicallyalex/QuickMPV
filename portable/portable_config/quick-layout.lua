local layout = {}
local function clamp(value, low, high) return math.max(low, math.min(high, value)) end

function layout.scale(width, height, dpi, display_width, display_height, override, minimum_height)
    if dpi <= 0 then dpi = 1 end
    local desktop = math.min(display_width / 1920, display_height / 1080)
    local resolution = clamp(math.sqrt(desktop > 0 and desktop / dpi or 1), .85, 1.45)
    local multiplier = clamp(tonumber(override) or 1, .75, 1.5)
    return math.min(.92 * dpi * resolution * multiplier, width / 280, height / (minimum_height or 440))
end

function layout.controller(width, height)
    local panel_width = math.min(500, width - 24)
    local panel_height = panel_width >= 390 and 62 or 72
    return (width - panel_width) / 2, height - panel_height - 10, panel_width, panel_height
end

function layout.menu(width, height, title, count, anchor)
    local mw = math.min(320, width-24)
    local rows = math.min(42, math.floor((height-title-28)/count))
    local mh = rows*count+12
    local x, y = width-mw-12, title+7
    if anchor then
        x = clamp(anchor[1]*width, 6, width-mw-6)
        y = clamp(anchor[2]*height, title+5, height-mh-6)
    end
    return x, y, mw, mh, rows
end

return layout
