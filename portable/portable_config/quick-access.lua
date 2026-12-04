local mp = require 'mp'
local utils = require 'mp.utils'
local access = {}

function access.bind(settings, panel, snapshot, actions, before_open)
    local folder = os.getenv('QUICKMPV_ACCESS_DIRECTORY')
    if not folder then
        return function() mp.osd_message('Open QuickMPV.exe to use Accessible Controls.',4) end
    end
    local request = utils.join_path(folder,'request.json')
    local response = utils.join_path(folder,'response.json')
    local staging = response..'.tmp'
    local worker
    local function clear_files()
        os.remove(request);os.remove(response);os.remove(staging)
    end

    local function change(message)
        local category = settings.pages[message.category]
        local row = category and category.rows[message.row]
        if not row then return 'That setting is unavailable.' end
        if row.action and message.kind=='setting-action' then
            row.action()
            return 'Opened '..row.label
        end
        local choice = row.choices and row.choices[message.choice]
        if message.kind=='setting' and choice then
            local _, feedback = settings.save(row,choice[1])
            return feedback
        end
        return 'That setting is unavailable.'
    end

    local function describe(state)
        local categories = {}
        local values = settings.snapshot()
        for i,page in ipairs(settings.pages) do
            local rows = {}
            for j,row in ipairs(page.rows) do
                local choices, selected = {}, 0
                local value = values[row.option]
                for k,choice in ipairs(row.choices or {}) do
                    choices[k] = choice[2]
                    if choice[1]==value then selected=k end
                end
                rows[j] = {
                    name=row.label, value=panel.value_label(row,value), current=selected,
                    choices=row.choices and choices or nil, action=row.action~=nil, help=row.description or '', timing=row.when or '',
                }
            end
            categories[i] = {name=page.name, rows=rows}
        end
        state.categories = categories
    end

    local function process(message)
        if message.kind=='setting' or message.kind=='setting-action' then return change(message) end
        if message.kind=='open' then
            if type(message.files)~='table' then return 'Choose a file first.' end
            for i,file in ipairs(message.files) do
                if type(file)=='string' and file~='' then
                    mp.commandv('loadfile',file,i==1 and 'replace' or 'append')
                end
            end
            return 'Opening media'
        end
        if message.kind=='snapshot' then return '' end
        local action = actions[message.id]
        if message.kind=='playback' and action then
            local value = message.value
            if message.id=='seek' or message.id=='volume' then
                if type(value)~='number' then return 'Enter a number first.' end
            end
            action(value)
            return ''
        end
        return 'That control is unavailable.'
    end

    local timer = mp.add_periodic_timer(.075,function()
        local file = io.open(request,'rb')
        if not file then return end
        local raw=file:read(65537);file:close();os.remove(request)
        local message=raw and #raw<=65536 and utils.parse_json(raw)
        if type(message)~='table' then return end
        local ok, feedback = pcall(process,message)
        local state = snapshot()
        if message.kind~='snapshot' or message.catalog==true then describe(state) end
        state.feedback = ok and feedback or 'QuickMPV could not complete that action.'
        local encoded = utils.format_json(state)
        local output = encoded and io.open(staging,'wb')
        if not output then return end
        local wrote = output:write(encoded)
        if output:close() and wrote then os.rename(staging,response) end
        os.remove(staging)
    end)
    timer:stop()

    return function()
        if worker then return end
        before_open()
        clear_files()
        timer:resume()
        local launcher = mp.command_native({'expand-path','~~/../QuickMPV.exe'})
        worker=mp.command_native_async({
            name='subprocess',playback_only=false,args={launcher,'--accessible-controls',tostring(utils.getpid())}
        },function(ok,result)
            worker=nil
            timer:stop()
            clear_files()
            if not ok or not result or result.status~=0 then
                mp.osd_message('Could not open Accessible Controls.',4)
            end
        end)
    end
end

return access
