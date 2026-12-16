extends AnimatedSprite2D

var facing := "down"
var movement_threshold := 4.0
var direction_hysteresis := 0.10
var cell_size := 1
var parts := {}

func configure_appearance(appearance_id: String) -> bool:
	var catalog: Variant = JSON.parse_string(FileAccess.get_file_as_string("res://ArtDemo/appearances.json"))
	if not catalog is Dictionary:
		return false
	var base_id := appearance_id
	var part_ids: Array = []
	for variant in catalog.get("accessory_variants", []):
		if variant.get("id", "") == appearance_id:
			base_id = str(variant.get("base", ""))
			var selected_parts: Variant = variant.get("parts", [])
			part_ids = selected_parts if selected_parts is Array else []
			break
	for entry in catalog.get("appearances", []):
		if entry.get("id", "") == base_id:
			var definition: Dictionary = entry.get("animation", {})
			var path: String = definition.get("atlas", "")
			if path.is_empty() or not ResourceLoader.exists(path, "Texture2D") or not configure(load(path) as Texture2D, definition):
				return false
			for part_id in part_ids:
				if not configure_part(catalog.get("parts", {}).get(part_id, {})):
					push_warning("無法載入外觀部件 " + str(part_id))
			show_parts(true)
			return true
	return false

func configure(atlas: Texture2D, definition: Dictionary) -> bool:
	stop()
	sprite_frames = null
	for layer in parts.values():
		var sprite := layer.sprite as Sprite2D
		remove_child(sprite)
		sprite.queue_free()
	parts.clear()
	var cell := int(definition.get("cell", 0))
	var walk_frames := int(definition.get("walk_frames", 0))
	var rows: Variant = definition.get("rows", [])
	var fps := float(definition.get("walk_fps", 10))
	var foot_y := float(definition.get("foot_y", cell))
	if atlas == null or cell <= 0 or walk_frames <= 1 or not rows is Array or rows.size() != 4 or \
			not is_finite(fps) or fps <= 0 or not is_finite(foot_y) or foot_y < 0 or foot_y > cell or \
			atlas.get_width() < cell * (walk_frames + 1) or atlas.get_height() < cell * rows.size():
		return false
	var seen := {}
	for direction in rows:
		if not direction is String or direction not in ["down", "up", "left", "right"] or seen.has(direction):
			return false
		seen[direction] = true
	var layouts: Dictionary = atlas.get_meta(&"cultivation_four_way_frames", {})
	var activity: Variant = definition.get("activities")
	var activity_path := str(activity.get("atlas", "")) if activity is Dictionary else ""
	var configured_poses: Variant = activity.get("poses") if activity is Dictionary else null
	var poses: Array = configured_poses if configured_poses is Array else []
	var key := [cell, walk_frames, fps, rows.duplicate(), activity_path, poses.duplicate()]
	var existing: WeakRef = layouts.get(key)
	var frames: SpriteFrames = existing.get_ref() if existing else null
	if frames == null:
		frames = build_frames(atlas, cell, walk_frames, fps, rows)
		append_activities(frames, activity_path, poses, cell)
		layouts[key] = weakref(frames)
		atlas.set_meta(&"cultivation_four_way_frames", layouts)
	sprite_frames = frames
	cell_size = cell
	centered = false
	offset = -Vector2(cell * 0.5, foot_y)
	reset_facing()
	return true

func configure_part(part: Dictionary) -> bool:
	const NAMES := {"outer": "OuterPart", "waist": "WaistPart", "head": "HeadPart"}
	var slot := str(part.get("slot", ""))
	if not NAMES.has(slot) or parts.has(slot):
		return false
	var atlas_path := str(part.get("atlas", ""))
	var height := float(part.get("height", 0))
	if height <= 0.0 or height > cell_size or not ResourceLoader.exists(atlas_path, "Texture2D"):
		return false
	var atlas := load(atlas_path) as Texture2D
	if atlas == null:
		return false
	var directions: Dictionary = part.get("directions", {})
	var frames := {}
	var anchors := {}
	var depths := {}
	for direction in ["down", "left", "right", "up"]:
		var entry: Dictionary = directions.get(direction, {})
		var rect: Array = entry.get("rect", [])
		var anchor: Array = entry.get("anchor", [])
		if rect.size() != 4 or anchor.size() != 2:
			return false
		var crop := Rect2(float(rect[0]), float(rect[1]), float(rect[2]), float(rect[3]))
		if not crop.has_area() or not Rect2(Vector2.ZERO, atlas.get_size()).encloses(crop):
			return false
		var frame := AtlasTexture.new()
		frame.atlas = atlas
		frame.region = crop
		frame.filter_clip = true
		frames[direction] = frame
		anchors[direction] = Vector2(float(anchor[0]), float(anchor[1]))
		depths[direction] = -1 if entry.get("behind", false) else (1 if slot == "head" else 0)
	var sprite := Sprite2D.new()
	sprite.name = NAMES[slot]
	add_child(sprite)
	parts[slot] = {"sprite": sprite, "frames": frames, "anchors": anchors, "depths": depths, "height": height}
	return true

func show_parts(upright: bool) -> void:
	for layer in parts.values():
		var sprite := layer.sprite as Sprite2D
		sprite.visible = upright
		if not upright:
			continue
		var frame := layer.frames[facing] as Texture2D
		sprite.texture = frame
		sprite.position = layer.anchors[facing]
		sprite.z_index = layer.depths[facing]
		sprite.scale = Vector2.ONE * (float(layer.height) / frame.get_height())

func build_frames(atlas: Texture2D, cell: int, walk_frames: int, fps: float, rows: Array) -> SpriteFrames:
	var frames := SpriteFrames.new()
	frames.remove_animation("default")
	for row in range(rows.size()):
		var direction: String = rows[row]
		var idle: String = "idle_" + direction
		var walk: String = "walk_" + direction
		frames.add_animation(idle)
		frames.add_animation(walk)
		frames.set_animation_speed(walk, fps)
		frames.set_animation_loop(walk, true)
		for column in range(walk_frames + 1):
			var tile := AtlasTexture.new()
			tile.atlas = atlas
			tile.region = Rect2(column * cell, row * cell, cell, cell)
			tile.filter_clip = true
			frames.add_frame(idle if column == 0 else walk, tile)
	return frames

func append_activities(frames: SpriteFrames, path: String, poses: Array, cell: int) -> void:
	if path.is_empty() or poses.is_empty() or not ResourceLoader.exists(path, "Texture2D"):
		return
	var atlas := load(path) as Texture2D
	const COLUMNS := 3
	if atlas == null or atlas.get_width() != COLUMNS * cell or atlas.get_height() < ceili(float(poses.size()) / COLUMNS) * cell:
		return
	for index in poses.size():
		var activity: Variant = poses[index]
		if not activity is String or activity.is_empty():
			continue
		var pose := StringName("activity_" + activity)
		if not frames.has_animation(pose):
			frames.add_animation(pose)
		else:
			# A repeated pose in the atlas adds another frame to the same work cycle.
			frames.set_animation_speed(pose, 2.0 if activity in ["rest", "cultivate"] else 4.0)
			frames.set_animation_loop(pose, true)
		var tile := AtlasTexture.new()
		tile.atlas = atlas
		@warning_ignore("integer_division")
		tile.region = Rect2((index % COLUMNS) * cell, (index / COLUMNS) * cell, cell, cell)
		tile.filter_clip = true
		frames.add_frame(pose, tile)

func update_activity(activity: String, world_paused: bool) -> void:
	if sprite_frames == null:
		return
	var next := "activity_" + activity
	var has_activity := not activity.is_empty() and sprite_frames.has_animation(next)
	show_parts(not has_activity)
	if not has_activity:
		next = "idle_" + facing
	flip_h = has_activity and facing == "left"
	if animation != next or not world_paused and not is_playing():
		play(next)
	if world_paused:
		pause()

func reset_facing() -> void:
	facing = "down"
	update_motion(Vector2.ZERO, false)

func update_motion(velocity: Vector2, world_paused: bool) -> void:
	if sprite_frames == null:
		return
	if world_paused:
		pause()
		return
	flip_h = false
	var moving := velocity.length_squared() > movement_threshold * movement_threshold
	if moving:
		var horizontally := "right" if velocity.x > 0 else "left"
		var vertically := "down" if velocity.y > 0 else "up"
		var x := absf(velocity.x)
		var y := absf(velocity.y)
		if absf(x - y) > maxf(x, y) * direction_hysteresis or facing not in [horizontally, vertically]:
			facing = horizontally if x > y else vertically
	show_parts(true)
	var next := ("walk_" if moving else "idle_") + facing
	if not sprite_frames.has_animation(next):
		next = "idle_" + facing
	if sprite_frames.has_animation(next) and (animation != next or not is_playing()):
		play(next)
