extends Control

const CATALOG := "res://ArtDemo/appearances.json"
const DEMO_WORLD := "res://ArtDemo/demo_world.json"
const FOUR_WAY_AVATAR := preload("res://ArtDemo/FourWayAvatar.gd")
const INK := Color("#132b24")
const PAPER := Color("#f1e7d0")
const GOLD := Color("#c5a56c")

var appearances: Array = []
var scene_art: TextureRect
var figure: TextureRect
var animated_figure := FOUR_WAY_AVATAR.new()
var animation_preview: Label
var portrait: TextureRect
var actor_name: Label
var costume: Label
var status: Label
var selector: OptionButton
var appearance_panel: PanelContainer
var appearance_button: Button
var inventory_button: Button
var skills_button: Button
var board_button: Button
var detail_panel: PanelContainer
var detail_title: Label
var detail_body: Label
var detail_key := ""
var demo: Dictionary = {}
var patrols: Array[Dictionary] = []
var walk_area := Rect2()
var player_position := Vector2.ZERO
var player_target := Vector2.ZERO
var movement_speed := 0.0
var area_title: Label
var gate_texture: Texture2D
var current_map := "gate"
var portals: Array[Dictionary] = []
var auto_button: Button
var activity_label: Label
var outing_buttons: HBoxContainer
var auto_timer: Timer
@onready var simulation: Node = $Simulation

func _ready() -> void:
	process_mode = Node.PROCESS_MODE_ALWAYS
	mouse_filter = Control.MOUSE_FILTER_IGNORE
	var world_data: Variant = JSON.parse_string(FileAccess.get_file_as_string(DEMO_WORLD))
	if world_data is Dictionary:
		demo = world_data
	var demo_theme := Theme.new()
	var font := SystemFont.new()
	font.font_names = PackedStringArray(["Microsoft JhengHei", "Noto Sans CJK TC"])
	demo_theme.default_font = font
	demo_theme.default_font_size = 18
	demo_theme.set_color("font_color", "Label", PAPER)
	theme = demo_theme

	var backdrop := ColorRect.new()
	backdrop.color = INK
	backdrop.mouse_filter = Control.MOUSE_FILTER_IGNORE
	add_child(backdrop)
	backdrop.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	scene_art = make_texture()
	scene_art.stretch_mode = TextureRect.STRETCH_KEEP_ASPECT_COVERED
	add_child(scene_art)
	scene_art.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)

	figure = make_texture()
	add_child(figure)
	figure.add_child(animated_figure)
	animation_preview = Label.new()
	animation_preview.text = "動畫樣稿"
	animation_preview.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	animation_preview.mouse_filter = Control.MOUSE_FILTER_IGNORE
	figure.add_child(animation_preview)
	animation_preview.set_anchors_and_offsets_preset(Control.PRESET_TOP_WIDE)
	animation_preview.hide()

	var title := Label.new()
	area_title = title
	title.text = "青雲宗  /  山門"
	title.add_theme_font_size_override("font_size", 34)
	title.add_theme_color_override("font_shadow_color", INK)
	title.add_theme_constant_override("shadow_offset_x", 2)
	title.add_theme_constant_override("shadow_offset_y", 2)
	title.mouse_filter = Control.MOUSE_FILTER_IGNORE
	add_child(title)
	title.position = Vector2(28, 22)
	var controls := Label.new()
	controls.text = "方向鍵 / WASD / 點地面移動"
	controls.add_theme_color_override("font_shadow_color", INK)
	controls.add_theme_constant_override("shadow_offset_x", 2)
	controls.add_theme_constant_override("shadow_offset_y", 2)
	controls.mouse_filter = Control.MOUSE_FILTER_IGNORE
	add_child(controls)
	controls.position = Vector2(28, 69)

	var panel := PanelContainer.new()
	appearance_panel = panel
	panel.hide()
	var frame := panel_style()
	panel.add_theme_stylebox_override("panel", frame)
	add_child(panel)
	panel.set_anchors_and_offsets_preset(Control.PRESET_CENTER_RIGHT)
	panel.offset_left = -280
	panel.offset_right = -24
	panel.offset_top = -195
	panel.offset_bottom = 195

	var column := VBoxContainer.new()
	column.add_theme_constant_override("separation", 10)
	panel.add_child(column)
	actor_name = Label.new()
	actor_name.add_theme_font_size_override("font_size", 25)
	column.add_child(actor_name)
	costume = Label.new()
	costume.add_theme_color_override("font_color", GOLD)
	column.add_child(costume)
	portrait = make_texture()
	portrait.custom_minimum_size.y = 210
	portrait.size_flags_vertical = Control.SIZE_EXPAND_FILL
	column.add_child(portrait)
	selector = OptionButton.new()
	selector.tooltip_text = "選擇角色外觀"
	selector.item_selected.connect(apply_appearance)
	column.add_child(selector)
	status = Label.new()
	status.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	column.add_child(status)
	var close_button := Button.new()
	close_button.text = "關閉"
	close_button.pressed.connect(set_appearance_panel.bind(false))
	column.add_child(close_button)

	var catalog: Variant = JSON.parse_string(FileAccess.get_file_as_string(CATALOG))
	if catalog is Dictionary:
		scene_art.texture = load_texture(catalog.get("scene", ""))
		gate_texture = scene_art.texture
		appearances = catalog.get("appearances", [])
	for entry: Dictionary in appearances:
		selector.add_item(entry.get("name", entry.get("id", "")))
	if appearances.is_empty():
		status.text = "外觀資料未載入"
	else:
		selector.select(0)
		apply_appearance(0)
	create_demo_controls()
	var patrol_benchmark := OS.get_cmdline_user_args().has("--patrol-crowd-smoke")
	if patrol_benchmark:
		var sample: Dictionary = demo.actors[1]
		for row in range(3):
			for patrol_column in range(5):
				var copy := sample.duplicate(true)
				var x := 0.18 + patrol_column * 0.085
				var y := 0.62 + row * 0.07
				copy.route = [[x, y], [x + 0.06, y - 0.035]]
				if (row + patrol_column) % 2 == 1:
					copy.route.reverse()
				demo.actors.append(copy)
	create_demo_actors()
	switch_map("gate")
	refresh_activity()
	resized.connect(layout_courtyard)
	layout_courtyard()
	if patrol_benchmark:
		measure_patrol_crowd.call_deferred()
		return
	if OS.get_cmdline_user_args().has("--art-demo-smoke"):
		verify_demo.call_deferred()

func measure_patrol_crowd() -> void:
	var start_usec := Time.get_ticks_usec()
	for sample in range(120):
		await RenderingServer.frame_post_draw
	var directions := {}
	var rendered := 0
	for index in range(patrols.size()):
		var sprite: AnimatedSprite2D = patrols[index].sprite
		if sprite == null or not sprite.is_visible_in_tree() or not String(sprite.animation).begins_with("walk_"):
			push_error("PATROL_CROWD: visible animation or shared frames failed")
			get_tree().quit(1)
			return
		var shares_player_frames := sprite.sprite_frames == animated_figure.sprite_frames
		if shares_player_frames != (index > 0):
			push_error("PATROL_CROWD: appearances do not use their independent shared atlases")
			get_tree().quit(1)
			return
		rendered += 1
		directions[sprite.animation] = true
	if rendered != 17 or directions.size() < 2:
		push_error("PATROL_CROWD: independent movement failed")
		get_tree().quit(1)
		return
	print("PATROL_CROWD_PASS frames=120 visible_npcs=", patrols.size(), " animated_npcs=", rendered,
		" directions=", directions.keys(), " viewport=", get_viewport_rect().size,
		" fps=", 120000000.0 / (Time.get_ticks_usec() - start_usec),
		" engine_static_bytes=", Performance.get_monitor(Performance.MEMORY_STATIC))
	get_tree().quit()

func toggle_appearance_panel() -> void:
	hide_details()
	set_appearance_panel(not appearance_panel.visible)

func set_appearance_panel(open: bool) -> void:
	if not open:
		selector.get_popup().hide()
	appearance_panel.visible = open

func _unhandled_key_input(event: InputEvent) -> void:
	if event.is_action_pressed("ui_cancel") and (appearance_panel.visible or detail_panel.visible):
		set_appearance_panel(false)
		hide_details()
		get_viewport().set_input_as_handled()

func _unhandled_input(event: InputEvent) -> void:
	if get_tree().paused:
		return
	if event is InputEventMouseButton and event.pressed and event.button_index == MOUSE_BUTTON_LEFT:
		move_to(get_local_mouse_position() / size)

func _process(delta: float) -> void:
	if get_tree().paused:
		animated_figure.update_motion(Vector2.ZERO, true)
		for actor in patrols:
			if actor.sprite != null:
				actor.sprite.update_motion(Vector2.ZERO, true)
		return
	if movement_speed <= 0.0:
		return
	var previous := player_position
	var direction := Vector2(
		int(Input.is_physical_key_pressed(KEY_D) or Input.is_physical_key_pressed(KEY_RIGHT)) -
			int(Input.is_physical_key_pressed(KEY_A) or Input.is_physical_key_pressed(KEY_LEFT)),
		int(Input.is_physical_key_pressed(KEY_S) or Input.is_physical_key_pressed(KEY_DOWN)) -
			int(Input.is_physical_key_pressed(KEY_W) or Input.is_physical_key_pressed(KEY_UP)))
	if not direction.is_zero_approx():
		player_position = clamp_position(player_position + direction.normalized() * movement_speed * delta)
		player_target = player_position
	else:
		player_position = player_position.move_toward(player_target, movement_speed * delta)
	for actor in patrols:
		var route: Array = actor["route"]
		var destination := as_point(route[actor["next"]])
		var current: Vector2 = actor["position"]
		actor["position"] = current.move_toward(destination, movement_speed * 0.4 * delta)
		if actor.sprite != null and actor.art.visible and delta > 0:
			actor.sprite.update_motion((Vector2(actor.position) - current) * size / delta, false)
		if actor["position"] == destination:
			actor["next"] = (int(actor["next"]) + 1) % route.size()
	if delta > 0.0:
		animated_figure.update_motion((player_position - previous) * size / delta, false)
	layout_courtyard()

func as_point(value: Array) -> Vector2:
	return Vector2(float(value[0]), float(value[1]))

func clamp_position(point: Vector2) -> Vector2:
	return point.clamp(walk_area.position, walk_area.end)

func move_to(point: Vector2) -> void:
	if walk_area.has_point(point):
		player_target = point

func create_demo_actors() -> void:
	if demo.is_empty():
		return
	var area: Array = demo["walk_area"]
	walk_area = Rect2(Vector2(area[0], area[1]), Vector2(area[2] - area[0], area[3] - area[1]))
	movement_speed = float(demo["movement_per_second"])
	player_position = clamp_position(as_point(demo["player_start"]))
	player_target = player_position
	for entry: Dictionary in demo["actors"]:
		var art := make_texture()
		var sprite: AnimatedSprite2D
		art.modulate = Color(entry["tint"])
		for appearance: Dictionary in appearances:
			if appearance["id"] == entry["appearance"]:
				art.texture = load_texture(appearance["image"])
				if appearance.has("animation"):
					var avatar := FOUR_WAY_AVATAR.new()
					if avatar.configure_appearance(entry["appearance"]):
						sprite = avatar
						art.add_child(sprite)
						art.self_modulate.a = 0
					else:
						avatar.free()
				break
		add_child(art)
		move_child(art, figure.get_index())
		var caption := Label.new()
		caption.text = entry["name"]
		caption.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
		caption.mouse_filter = Control.MOUSE_FILTER_IGNORE
		art.add_child(caption)
		caption.set_anchors_and_offsets_preset(Control.PRESET_TOP_WIDE)
		patrols.append({"art": art, "sprite": sprite, "position": as_point(entry["route"][0]), "route": entry["route"], "next": 1})

func layout_courtyard() -> void:
	place_figure(figure, player_position, 0.25)
	animated_figure.position = Vector2(figure.size.x / 2, figure.size.y)
	animated_figure.scale = Vector2.ONE * (figure.size.y / animated_figure.cell_size)
	for actor in patrols:
		place_figure(actor["art"], actor["position"], 0.20)
		if actor.sprite != null:
			actor.sprite.position = Vector2(actor.art.size.x / 2, actor.art.size.y)
			actor.sprite.scale = Vector2.ONE * actor.art.size.y / actor.sprite.cell_size
	if not demo.is_empty():
		board_button.position = as_point(demo["board_position"]) * size - board_button.size / 2
	for portal in portals:
		var button: Button = portal["button"]
		button.position = as_point(portal["position"]) * size - button.size / 2

func place_figure(art: TextureRect, point: Vector2, scale_ratio: float) -> void:
	var height := size.y * scale_ratio
	art.size = Vector2(height * 0.68, height)
	art.position = point * size - Vector2(art.size.x / 2, art.size.y)

func panel_style() -> StyleBoxFlat:
	var frame := StyleBoxFlat.new()
	frame.bg_color = Color("#132b24ed")
	frame.border_color = GOLD
	frame.set_border_width_all(1)
	frame.set_corner_radius_all(6)
	frame.content_margin_left = 18
	frame.content_margin_right = 18
	frame.content_margin_top = 16
	frame.content_margin_bottom = 16
	return frame

func create_demo_controls() -> void:
	board_button = Button.new()
	board_button.text = "任務公告板"
	add_child(board_button)
	board_button.pressed.connect(show_details.bind("bulletin", "任務公告板"))
	move_child(board_button, appearance_panel.get_index())

	var bar := HBoxContainer.new()
	bar.add_theme_constant_override("separation", 8)
	add_child(bar)
	bar.set_anchors_and_offsets_preset(Control.PRESET_CENTER_BOTTOM)
	bar.offset_left = -232
	bar.offset_right = 232
	bar.offset_top = -62
	bar.offset_bottom = -16
	appearance_button = add_action(bar, "人物", toggle_appearance_panel)
	inventory_button = add_action(bar, "背包", show_details.bind("inventory", "持有物品"))
	skills_button = add_action(bar, "技能", show_details.bind("skills", "角色技能"))
	auto_button = add_action(bar, "自動執行", toggle_automatic)
	auto_button.toggle_mode = true
	auto_timer = Timer.new()
	auto_timer.wait_time = 0.5
	auto_timer.timeout.connect(tick_automatic)
	add_child(auto_timer)
	activity_label = Label.new()
	activity_label.position = Vector2(28, 104)
	activity_label.add_theme_color_override("font_shadow_color", INK)
	activity_label.add_theme_constant_override("shadow_offset_x", 2)
	activity_label.add_theme_constant_override("shadow_offset_y", 2)
	activity_label.mouse_filter = Control.MOUSE_FILTER_IGNORE
	add_child(activity_label)

	detail_panel = PanelContainer.new()
	detail_panel.add_theme_stylebox_override("panel", panel_style())
	add_child(detail_panel)
	detail_panel.set_anchors_and_offsets_preset(Control.PRESET_CENTER_RIGHT)
	detail_panel.offset_left = -300
	detail_panel.offset_right = -24
	detail_panel.offset_top = -140
	detail_panel.offset_bottom = 140
	detail_panel.hide()
	var column := VBoxContainer.new()
	column.add_theme_constant_override("separation", 12)
	detail_panel.add_child(column)
	detail_title = Label.new()
	detail_title.add_theme_font_size_override("font_size", 25)
	column.add_child(detail_title)
	detail_body = Label.new()
	detail_body.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	detail_body.size_flags_vertical = Control.SIZE_EXPAND_FILL
	column.add_child(detail_body)
	outing_buttons = HBoxContainer.new()
	column.add_child(outing_buttons)
	add_action(outing_buttons, "採藥", run_outing.bind("gather"))
	add_action(outing_buttons, "購買回復藥", run_outing.bind("buy"))
	outing_buttons.hide()
	add_action(column, "關閉", hide_details)

func add_action(parent: Container, label: String, handler: Callable) -> Button:
	var button := Button.new()
	button.text = label
	button.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	parent.add_child(button)
	button.pressed.connect(handler)
	return button

func show_details(key: String, heading: String) -> void:
	set_appearance_panel(false)
	if detail_panel.visible and detail_key == key:
		hide_details()
		return
	detail_key = key
	detail_title.text = heading
	outing_buttons.visible = key == "outings"
	match key:
		"inventory": detail_body.text = simulation.call("InventoryText")
		"outings": detail_body.text = "選擇外出行動。" + "\n" + str(simulation.call("ActivityText"))
		_: detail_body.text = "\n\n".join(PackedStringArray(demo.get(key, [])))
	detail_panel.show()

func hide_details() -> void:
	detail_panel.hide()
	detail_key = ""

func switch_map(destination: String) -> void:
	if destination == "outings":
		show_details("outings", "外出")
		return
	var maps: Dictionary = demo.get("maps", {})
	if not maps.has(destination):
		return
	var definition: Dictionary = maps[destination]
	current_map = destination
	hide_details()
	set_appearance_panel(false)
	area_title.text = definition["name"]
	scene_art.texture = gate_texture if destination == "gate" else load_texture(definition.get("image", ""))
	board_button.visible = destination == "gate"
	for actor in patrols:
		actor["art"].visible = destination == "gate"
		if actor.sprite != null:
			actor.sprite.reset_facing()
			if destination != "gate":
				actor.sprite.pause()
	for portal in portals:
		portal["button"].queue_free()
	portals.clear()
	for link: Dictionary in definition["portals"]:
		var portal_button := Button.new()
		portal_button.text = link["label"]
		add_child(portal_button)
		move_child(portal_button, appearance_panel.get_index())
		portal_button.pressed.connect(switch_map.bind(link["target"]))
		portals.append({"button": portal_button, "position": link["position"], "target": link["target"]})
	player_position = clamp_position(as_point(demo["player_start"]))
	player_target = player_position
	animated_figure.reset_facing()
	layout_courtyard()

func toggle_automatic() -> void:
	simulation.call("SetAutomatic", auto_button.button_pressed)
	if auto_button.button_pressed:
		auto_timer.start()
	else:
		auto_timer.stop()
	refresh_activity()

func tick_automatic() -> void:
	if get_tree().paused:
		return
	simulation.call("AdvanceAutomatic")
	refresh_activity()
	if detail_key == "inventory":
		detail_body.text = simulation.call("InventoryText")

func refresh_activity() -> void:
	var active: bool = simulation.call("IsAutomatic")
	auto_button.set_pressed_no_signal(active)
	auto_button.text = "停止自動" if active else "自動執行"
	if not active:
		auto_timer.stop()
	activity_label.text = simulation.call("ActivityText")

func run_outing(action: String) -> void:
	if get_tree().paused:
		detail_body.text = "目前暫停中。"
		return
	var result: String = simulation.call("RunOuting", action)
	refresh_activity()
	detail_body.text = result + "\n" + activity_label.text

func make_texture() -> TextureRect:
	var result := TextureRect.new()
	result.expand_mode = TextureRect.EXPAND_IGNORE_SIZE
	result.stretch_mode = TextureRect.STRETCH_KEEP_ASPECT_CENTERED
	result.mouse_filter = Control.MOUSE_FILTER_IGNORE
	return result

func load_texture(path: String) -> Texture2D:
	if ResourceLoader.exists(path, "Texture2D"):
		return load(path) as Texture2D
	if FileAccess.file_exists(path):
		var image := Image.load_from_file(path)
		if image != null and not image.is_empty():
			return ImageTexture.create_from_image(image)
	return null

func apply_appearance(index: int) -> void:
	var entry: Dictionary = appearances[index]
	actor_name.text = entry.get("name", "")
	costume.text = entry.get("outfit", "")
	figure.texture = load_texture(entry.get("image", ""))
	portrait.texture = figure.texture
	var animation_definition: Dictionary = entry.get("animation", {})
	var animation_ready := animated_figure.configure(load_texture(animation_definition.get("atlas", "")), animation_definition)
	animated_figure.visible = animation_ready
	figure.self_modulate.a = 0.0 if animation_ready else 1.0
	animation_preview.visible = animation_ready and animation_definition.get("status") == "placeholder"
	if not animation_definition.is_empty() and not animation_ready:
		push_warning("缺少四方向動畫，使用原人物圖：" + str(entry["id"]))
	if scene_art.texture == null or figure.texture == null:
		status.text = "素材尚未匯入"
	else:
		status.text = ""

func verify_demo() -> void:
	if scene_art.texture == null or appearances.size() != 2 or figure.texture == null:
		push_error("ART_DEMO: missing catalog textures")
		get_tree().quit(1)
		return
	if appearance_panel.visible or detail_panel.visible or selector.get_popup().visible:
		push_error("ART_DEMO: menu is visible at launch")
		get_tree().quit(1)
		return
	if not verify_animation():
		push_error("ART_DEMO: four-way animation verification failed")
		get_tree().quit(1)
		return
	if patrols.size() != 2 or patrols[0].sprite == null or patrols[1].sprite == null or patrols[1].sprite.sprite_frames != animated_figure.sprite_frames:
		push_error("ART_DEMO: animated patrol or shared frames missing")
		get_tree().quit(1)
		return
	if OS.get_cmdline_user_args().has("--measure-patrol"):
		var start_usec := Time.get_ticks_usec()
		var moved := {}
		for sample in range(120):
			await RenderingServer.frame_post_draw
			for index in range(patrols.size()):
				if String(patrols[index].sprite.animation).begins_with("walk_"):
					moved[index] = true
		if moved.size() != 2:
			push_error("ART_DEMO: visible patrol never walked")
			get_tree().quit(1)
			return
		print("PATROL_RENDER frames=120 visible_npcs=2 animated_npcs=2 viewport=", get_viewport_rect().size,
			" fps=", 120000000.0 / (Time.get_ticks_usec() - start_usec),
			" engine_static_bytes=", Performance.get_monitor(Performance.MEMORY_STATIC))
	appearance_button.pressed.emit()
	if not appearance_panel.visible:
		push_error("ART_DEMO: menu did not open")
		get_tree().quit(1)
		return
	var first := figure.texture
	selector.select(1)
	selector.item_selected.emit(1)
	if figure.texture == null or figure.texture == first or portrait.texture != figure.texture:
		push_error("ART_DEMO: appearance switch failed")
		get_tree().quit(1)
		return
	if OS.get_cmdline_user_args().has("--measure-patrol"):
		await RenderingServer.frame_post_draw
		var actor_image := get_viewport().get_texture().get_image().get_region(Rect2i(figure.get_global_rect().grow(8)))
		if actor_image.save_png("user://female-atlas-actor.png") != OK:
			push_error("ART_DEMO: could not capture the selected atlas in the courtyard")
			get_tree().quit(1)
			return
	if patrols.size() != 2 or patrols.any(func(actor: Dictionary) -> bool: return actor["art"].texture == null):
		push_error("ART_DEMO: missing test actors or their appearance")
		get_tree().quit(1)
		return
	var start := player_position
	var patrol_start: Vector2 = patrols[0]["position"]
	move_to(walk_area.get_center())
	_process(0.1)
	if player_position == start or patrols[0]["position"] == patrol_start or not walk_area.has_point(player_position):
		push_error("ART_DEMO: courtyard movement failed")
		get_tree().quit(1)
		return
	set_anchors_and_offsets_preset(Control.PRESET_TOP_LEFT)
	for preview_size: Vector2 in [Vector2(1280, 720), Vector2(1920, 1080)]:
		size = preview_size
		await get_tree().process_frame
		await get_tree().process_frame
		var bounds := Rect2(global_position, size)
		if size != preview_size or not bounds.encloses(selector.get_global_rect()) or not bounds.encloses(skills_button.get_global_rect()):
			push_error("ART_DEMO: selector exceeds layout " + str(preview_size))
			get_tree().quit(1)
			return
	var escape := InputEventKey.new()
	escape.keycode = KEY_ESCAPE
	escape.pressed = true
	_unhandled_key_input(escape)
	if appearance_panel.visible or selector.get_popup().visible:
		push_error("ART_DEMO: menu did not close")
		get_tree().quit(1)
		return
	inventory_button.pressed.emit()
	if not detail_panel.visible or detail_body.text != simulation.call("InventoryText"):
		push_error("ART_DEMO: inventory not displayed")
		get_tree().quit(1)
		return
	skills_button.pressed.emit()
	if not detail_panel.visible or not detail_body.text.contains("青雲拳法"):
		push_error("ART_DEMO: skills not displayed")
		get_tree().quit(1)
		return
	board_button.pressed.emit()
	if not detail_panel.visible or not detail_body.text.contains("整理山門"):
		push_error("ART_DEMO: bulletin not displayed")
		get_tree().quit(1)
		return
	_unhandled_key_input(escape)
	if detail_panel.visible:
		push_error("ART_DEMO: bulletin did not close")
		get_tree().quit(1)
		return
	for destination: String in ["hall", "cave"]:
		var gate_portals := portals.filter(func(portal: Dictionary) -> bool: return portal["target"] == destination)
		gate_portals[0]["button"].pressed.emit()
		if current_map != destination or scene_art.texture == null or board_button.visible:
			push_error("ART_DEMO: portal did not load " + destination)
			get_tree().quit(1)
			return
		portals[0]["button"].pressed.emit()
		if current_map != "gate" or not board_button.visible:
			push_error("ART_DEMO: return portal failed")
			get_tree().quit(1)
			return
	var start_seconds: int = simulation.call("WorldSeconds")
	var start_herbs: int = simulation.call("Balance", "herb")
	var start_money: int = simulation.call("Balance", "spirit-stone")
	portals[2]["button"].pressed.emit()
	if detail_key != "outings":
		push_error("ART_DEMO: outing portal failed")
		get_tree().quit(1)
		return
	outing_buttons.get_child(1).pressed.emit()
	if simulation.call("Balance", "spirit-stone") >= start_money or simulation.call("WorldSeconds") <= start_seconds:
		push_error("ART_DEMO: purchase did not settle: " + detail_body.text)
		get_tree().quit(1)
		return
	outing_buttons.get_child(0).pressed.emit()
	if simulation.call("Balance", "herb") <= start_herbs or simulation.call("PlayerInHomeRegion"):
		push_error("ART_DEMO: gather did not produce herbs: " + detail_body.text)
		get_tree().quit(1)
		return
	auto_button.button_pressed = true
	auto_button.pressed.emit()
	var actions_on_return := -1
	for iteration in range(150):
		tick_automatic()
		if simulation.call("PlayerInHomeRegion"):
			actions_on_return = simulation.call("PlayerActions")
			break
	if actions_on_return < 0:
		push_error("ART_DEMO: autonomous player did not return from gathering")
		get_tree().quit(1)
		return
	for iteration in range(150):
		tick_automatic()
		if simulation.call("PlayerActions") > actions_on_return:
			break
	if simulation.call("PlayerActions") <= actions_on_return:
		push_error("ART_DEMO: autonomous player selected no action after returning")
		get_tree().quit(1)
		return
	auto_button.button_pressed = false
	auto_button.pressed.emit()
	var stopped_at: int = simulation.call("WorldSeconds")
	tick_automatic()
	if simulation.call("IsAutomatic") or not auto_timer.is_stopped() or simulation.call("WorldSeconds") != stopped_at:
		push_error("ART_DEMO: autonomy did not stop")
		get_tree().quit(1)
		return
	print("ART_DEMO_SMOKE_PASS actors=3 animation=four-way-idle-walk maps=3 portals=roundtrip gather=settled buy=settled autonomy=return-continue-stop layouts=1280x720,1920x1080")
	get_tree().quit()

func verify_animation() -> bool:
	if not animated_figure.visible or not animation_preview.visible:
		return false
	var directions := {"right": Vector2.RIGHT, "left": Vector2.LEFT, "up": Vector2.UP, "down": Vector2.DOWN}
	for direction: String in directions:
		player_position = walk_area.get_center()
		move_to(player_position + directions[direction] * 0.03)
		_process(0.03)
		if animated_figure.animation != "walk_" + direction or animated_figure.sprite_frames.get_frame_count("walk_" + direction) != 6:
			return false
		animated_figure.frame = 3
		animated_figure.update_motion(directions[direction] * 30, false)
		if animated_figure.frame != 3:
			return false
		player_target = player_position
		_process(0.03)
		if animated_figure.animation != "idle_" + direction:
			return false
	animated_figure.update_motion(Vector2(61, 60), false)
	animated_figure.update_motion(Vector2(60, 61), false)
	if animated_figure.animation != "walk_down":
		return false
	get_tree().paused = true
	var when_paused := player_position
	_process(0.03)
	var paused_frame := animated_figure.frame
	tick_automatic()
	var held := not animated_figure.is_playing() and player_position == when_paused and animated_figure.frame == paused_frame
	get_tree().paused = false
	if not held:
		return false
	animated_figure.update_motion(Vector2.DOWN * 30, false)
	if not animated_figure.is_playing():
		return false
	var second := FOUR_WAY_AVATAR.new()
	figure.add_child(second)
	second.hide()
	var animation_definition: Dictionary = appearances[0]["animation"].duplicate()
	var atlas := load_texture(animation_definition["atlas"])
	animation_definition["foot_y"] -= 1
	if not second.configure(atlas, animation_definition) or second.sprite_frames != animated_figure.sprite_frames or second.offset == animated_figure.offset:
		second.queue_free()
		return false
	second.update_motion(Vector2.LEFT * 30, false)
	var independent := second.animation == "walk_left" and animated_figure.animation == "walk_down"
	animation_definition["walk_fps"] += 1
	var distinct_layout := second.configure(atlas, animation_definition) and second.sprite_frames != animated_figure.sprite_frames
	animation_definition["foot_y"] = float(animation_definition["cell"]) + 1
	var rejected := not second.configure(load_texture(animation_definition["atlas"]), animation_definition) and second.sprite_frames == null
	second.queue_free()
	if not independent or not rejected or not distinct_layout:
		return false
	switch_map("hall")
	var reset := animated_figure.animation == "idle_down"
	switch_map("gate")
	var female_animation: Dictionary = appearances[1]["animation"]
	appearances[1].erase("animation")
	apply_appearance(1)
	var fallback := not animated_figure.visible and figure.texture != null and figure.self_modulate.a == 1.0
	appearances[1]["animation"] = female_animation
	apply_appearance(1)
	var female_ready: bool = animated_figure.visible and patrols[0].sprite != null and animated_figure.sprite_frames == patrols[0].sprite.sprite_frames
	for direction: String in directions:
		if not female_ready:
			break
		animated_figure.update_motion(directions[direction] * 30, false)
		female_ready = animated_figure.animation == "walk_" + direction and animated_figure.sprite_frames.get_frame_count("walk_" + direction) == 6
	apply_appearance(0)
	if female_ready and fallback:
		print("ART_DEMO_FEMALE_ATLAS_PASS directions=4 walk_frames=6 shared=true fallback=true")
	return reset and fallback and female_ready
