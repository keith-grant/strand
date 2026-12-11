@hybrid
Feature: Native and web automation share the real application

  Scenario: A nested edit survives native Save As and an application restart
    Given a project with a root manuscript named "Manuscript"
    And "Manuscript" contains a child scene "Chapter One"
    And "Chapter One" contains a child scene "Arrival"
    And "Arrival" contains the prose "She arrived."
    And I open "Manuscript" in the editor
    And I remember the scene identities
    And I place the caret at the start of "Chapter One" on the child side
    When I type "Chapter one. "
    And I save a new file using the native File menu and Save As dialog
    Then "Chapter One" should own the prose "Chapter one. "
    And "Arrival" should own the prose "She arrived."
    And "Arrival" should be a child of "Chapter One"
    When I restart the application on the saved project
    Then the editor should show the prose "Chapter one. She arrived."
    And all scene identities should be unchanged
    And the project structure should remain valid
